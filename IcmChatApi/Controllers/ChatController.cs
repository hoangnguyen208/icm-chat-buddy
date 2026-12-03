using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using IcmChatApi.Answering;
using IcmChatApi.Conversations;
using IcmChatApi.Investigation;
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
    private readonly IConversationStore _conversations;

    public ChatController(
        IcmAssistant assistant, ILogger<ChatController> logger, ChatRateLimitOptions rateLimits, IConversationStore conversations)
    {
        _conversations = conversations;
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
    public Task<ActionResult<ChatAnswer>> Ask(ChatRequest request, CancellationToken cancellationToken) =>
        RespondAsync(() => AnswerTurnAsync(request, cancellationToken), cancellationToken);

    /// <summary>
    /// For reports with several problems: splits the report into symptoms, searches each, then answers with the same
    /// validation as POST /api/chat. Slower (one extra model call); the response lists the searches made.
    /// </summary>
    [HttpPost("investigate")]
    [ProducesResponseType<ChatAnswer>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public Task<ActionResult<ChatAnswer>> Investigate(
        ChatRequest request, [FromServices] IncidentInvestigator investigator, CancellationToken cancellationToken) =>
        RespondAsync(() => AnswerTurnAsync(request, cancellationToken, investigator: investigator), cancellationToken);

    /// <summary>Maps the answer step's failures to responses, identically for every JSON endpoint.</summary>
    private async Task<ActionResult<ChatAnswer>> RespondAsync(Func<Task<ChatAnswer>> turn, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await turn());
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
        TypedResults.ServerSentEvents(StreamAsync(request, cancellationToken));

    private async IAsyncEnumerable<SseItem<object>> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        // The assistant reports retrieval through a callback in the middle of AskAsync; a channel turns that into
        // a stream the response can enumerate while the model call is still running.
        var events = Channel.CreateUnbounded<SseItem<object>>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var producer = ProduceAsync(request, events.Writer, ct);

        await foreach (var item in events.Reader.ReadAllAsync(ct))
        {
            yield return item;
        }

        await producer;
    }

    private async Task ProduceAsync(ChatRequest request, ChannelWriter<SseItem<object>> events, CancellationToken ct)
    {
        try
        {
            // TryWrite: the channel is unbounded, so writes never wait and cannot fail while it is open.
            var answer = await AnswerTurnAsync(request, ct, retrieved =>
            {
                events.TryWrite(new SseItem<object>(
                    new RetrievedEvent(retrieved.Select(r => new RetrievedIncident(r.IncidentId, r.Title, r.Score)).ToList()),
                    "retrieved"));
                return ValueTask.CompletedTask;
            });
            events.TryWrite(new SseItem<object>(answer, "answer"));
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

    /// <summary>One conversation turn, shared by both endpoints: load history, answer, remember the turn.</summary>
    private async Task<ChatAnswer> AnswerTurnAsync(
        ChatRequest request, CancellationToken ct, Func<IReadOnlyList<IcmSearchResult>, ValueTask>? onRetrieved = null,
        IncidentInvestigator? investigator = null)
    {
        // An unknown or expired id simply starts over with no history, under the id the client sent.
        var conversationId = request.ConversationId ?? Guid.NewGuid().ToString("N");
        var history = request.ConversationId is null ? [] : await _conversations.GetAsync(conversationId, ct);

        ValidatedAnswer answer;
        IReadOnlyList<string>? searches = null;
        if (investigator is null)
        {
            answer = await _assistant.AskAsync(request.Query, ct, onRetrieved, history);
        }
        else
        {
            (answer, searches) = await investigator.InvestigateAsync(request.Query, history, ct);
        }

        await _conversations.AppendAsync(conversationId,
            new ConversationTurn(request.Query, answer.Diagnosis, answer.Citations.Select(c => c.IncidentId).ToList()), ct);
        return ChatAnswer.From(answer, conversationId, searches);
    }

    private static SseItem<object> Error(int status, string title, string detail) =>
        new(new StreamError(status, title, detail), "error");
}
