using System.ComponentModel;
using IcmChatApi.Incidents;
using IcmChatApi.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using ChatResponse = IcmChatApi.Models.ChatResponse;

namespace IcmChatApi.Controllers;

[ApiController]
[Route("api/[controller]")]
public class ChatController : ControllerBase
{
    private readonly IChatClient _chatClient;
    private readonly VectorStoreCollection<string, IcmChunk> _icmCollection;
    private readonly IncidentCatalog _incidentCatalog;
    private readonly ILogger<ChatController> _logger;

    private readonly ChatOptions _chatOptions = new();
    private const string SearchToolName = "search_icm";

    public ChatController(
        IChatClient chatClient, 
        VectorStoreCollection<string, IcmChunk> icmCollection,
        IncidentCatalog incidentCatalog,
        ILogger<ChatController> logger
    )
    {
        _chatClient = chatClient;
        _icmCollection = icmCollection;
        _incidentCatalog = incidentCatalog;
        _logger = logger;

        _chatOptions.Tools =
        [
            AIFunctionFactory.Create(SearchIcmAsync, SearchToolName)
        ];
    }
    [HttpPost]
    public async Task<ActionResult<ChatResponse>> SendQuery(ChatRequest query)
    {
        try
        {
            var messages = new List<ChatMessage>
            {
                new ChatMessage(ChatRole.System, SystemPrompt),
                new ChatMessage(ChatRole.User, query.Query)
            };
            var res = await _chatClient.GetResponseAsync(messages, _chatOptions);

            return Ok(new ChatResponse
            {
                Message = res.Text,
                Status = "Success"
            });
        }
        catch (OperationCanceledException)
        {
            return StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    [Description("Search for infomation using a phrase or keyword. Relies on ICM which already being loaded")]
    private async Task<IEnumerable<IcmSearchResult>> SearchIcmAsync([Description("The phrase is to search for")]string searchPhrase)
    {
        var topRes = _icmCollection.SearchAsync(searchPhrase, top: 5);
        return await topRes.Select(res =>
        {
            var incidentId = Path.GetFileNameWithoutExtension(res.Record.DocumentId);
            if (!_incidentCatalog.TryGet(incidentId, out var info))
            {
                _logger.LogWarning("Incident {IncidentId} is indexed but missing from the catalog", incidentId);
            }
            return new IcmSearchResult(
                incidentId, 
                res.Score,
                res.Record.Content,
                info?.Title
            );    
        }).ToListAsync();
    }

    private const string SystemPrompt = 
        $"""
            You are an ICM Buddy assistant that answers questions ONLY using information retrieved from ICM incidents.
            
            Rules:
            - You MUST call the {SearchToolName} tool before answering any question.
            - Use {SearchToolName} with relevant keywords extracted from the user's question.
            - Answer ONLY using the information returned by {SearchToolName}.
            - Do NOT use external knowledge.
            - Do NOT guess or speculate.
            - If the retrieved information is empty or not sufficient, respond with: "Not enough data in ICM history".
            
            Response format:
            - Use simple markdown only.
            - Structure your response as follows:
            
            Diagnosis:
            - Brief explanation based on retrieved incidents.
            
            Recommended actions:
            - Concrete actions taken in past incidents.
            
            Related incidents:
            - List incident IDs and a short reason for relevance.
        """;
}