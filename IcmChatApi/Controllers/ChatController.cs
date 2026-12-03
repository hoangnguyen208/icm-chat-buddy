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
}
