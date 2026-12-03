using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using IcmChatApi.Answering;
using IcmChatApi.Models;
using IcmChatApi.RateLimiting;
using Microsoft.AspNetCore.Mvc;

namespace IcmChatApi.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class ChatController : ControllerBase
{
    private readonly IcmAssistant _assistant;
    private readonly ILogger<ChatController> _logger;
    private readonly ChatRateLimitOptions _rateLimits;

    public ChatController(IcmAssistant assistant, ILogger<ChatController> logger, ChatRateLimitOptions rateLimits)
    {
        _assistant = assistant;
        _logger = logger;
        _rateLimits = rateLimits;
    }

    /// <summary>Diagnoses an incident from historical ICM incidents, with validated citations.</summary>
    [HttpPost]
    [ProducesResponseType<ChatAnswer>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<ChatAnswer>> Ask(ChatRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await _assistant.AskAsync(request.Query, cancellationToken);
            return Ok(ChatAnswer.From(answer));
        }
        catch (AnswerFormatException ex)
        {
            // Upstream (the model) misbehaved, not the client and not our code: 502. Details stay in logs.
            _logger.LogError(ex, "The model did not return a valid answer");
            return Problem(
                title: "The language model returned an invalid answer.",
                detail: "Please try again.",
                statusCode: StatusCodes.Status502BadGateway);
        }
        catch (ModelBusyException)
        {
            // Every model slot is busy and the queue is full: shed load now instead of queueing without bound.
            _logger.LogWarning("Chat request rejected: model busy; retry after {RetryAfterSeconds}s", _rateLimits.BusyRetryAfterSeconds);
            Response.Headers.RetryAfter = _rateLimits.BusyRetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Problem(
                title: "The service is busy.",
                detail: $"Please retry after {_rateLimits.BusyRetryAfterSeconds} seconds.",
                statusCode: StatusCodes.Status429TooManyRequests);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client disconnected; nobody will read the response.
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        // Anything else propagates to the global exception handler (Program.cs), which logs it
        // and returns a generic ProblemDetails without exception details.
    }

    /// <summary>
    /// Same answer as POST /api/chat, as server-sent events: "retrieved" (the evidence, before the model call),
    /// then "answer" (validated) or "error". Validation errors (400) and the per-client limit (429) happen before
    /// the stream starts; later failures arrive as an "error" event because the 200 status is already sent.
    /// </summary>
    [HttpPost("stream")]
    [Produces("text/event-stream")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    public IResult AskStream(ChatRequest request, CancellationToken cancellationToken) =>
        TypedResults.ServerSentEvents(StreamAsync(request.Query, cancellationToken));

    private async IAsyncEnumerable<SseItem<object>> StreamAsync(string query, [EnumeratorCancellation] CancellationToken ct)
    {
        // The assistant reports retrieval through a callback in the middle of AskAsync; a channel turns that into
        // a stream the response can enumerate while the model call is still running.
        var events = Channel.CreateUnbounded<SseItem<object>>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var producer = ProduceAsync(query, events.Writer, ct);

        await foreach (var item in events.Reader.ReadAllAsync(ct))
        {
            yield return item;
        }

        await producer;
    }

    private async Task ProduceAsync(string query, ChannelWriter<SseItem<object>> events, CancellationToken ct)
    {
        try
        {
            // TryWrite: the channel is unbounded, so writes never wait and cannot fail while it is open.
            var answer = await _assistant.AskAsync(query, ct, retrieved =>
            {
                events.TryWrite(new SseItem<object>(
                    new RetrievedEvent(retrieved.Select(r => new RetrievedIncident(r.IncidentId, r.Title, r.Score)).ToList()),
                    "retrieved"));
                return ValueTask.CompletedTask;
            });
            events.TryWrite(new SseItem<object>(ChatAnswer.From(answer), "answer"));
        }
        catch (AnswerFormatException ex)
        {
            _logger.LogError(ex, "The model did not return a valid answer");
            events.TryWrite(Error(StatusCodes.Status502BadGateway, "The language model returned an invalid answer.", "Please try again."));
        }
        catch (ModelBusyException)
        {
            _logger.LogWarning("Chat request rejected: model busy; retry after {RetryAfterSeconds}s", _rateLimits.BusyRetryAfterSeconds);
            events.TryWrite(Error(StatusCodes.Status429TooManyRequests, "The service is busy.",
                $"Please retry after {_rateLimits.BusyRetryAfterSeconds} seconds."));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Client disconnected; nobody is reading.
        }
        catch (Exception ex)
        {
            // Headers are sent, so the global exception handler cannot turn this into a 500; report it as an event.
            _logger.LogError(ex, "Streaming chat request failed");
            events.TryWrite(Error(StatusCodes.Status500InternalServerError, "An unexpected error occurred.", "Please try again."));
        }
        finally
        {
            events.TryComplete();
        }
    }

    private static SseItem<object> Error(int status, string title, string detail) =>
        new(new StreamError(status, title, detail), "error");
}
