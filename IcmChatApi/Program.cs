using System.Text.Json.Serialization;
using IcmChatApi.Answering;
using IcmChatApi.Conversations;
using IcmChatApi.Investigation;
using IcmChatApi.Extensions;
using IcmChatApi.Incidents;
using IcmChatApi.Models;
using IcmChatApi.RateLimiting;
using IcmChatApi.Retrieval;
using IcmChatApi.Telemetry;
using Microsoft.Extensions.AI;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.AddServiceDefaults();

builder.AddRedisDistributedCache("cache");
var rateLimits = builder.Configuration.GetSection("RateLimiting").Get<ChatRateLimitOptions>() ?? new ChatRateLimitOptions();
builder.Services.AddSingleton(rateLimits);

bool useAzure = builder.Configuration.GetValue<bool>("useAzure");
VectorScoreKind scoreKind;
if (!useAzure)
{
    scoreKind = VectorScoreKind.CosineDistance;
    builder
        .AddOllamaApiClient("embeddings", configureSettings: s =>
        {
            s.DisableTracing = true;
        })
        .AddEmbeddingGenerator()
        .UseOpenTelemetry(configure: c => c.EnableSensitiveData = builder.Environment.IsDevelopment());

    var sqlConnectionString = builder.Configuration.GetConnectionString("vector-store") ?? throw new InvalidOperationException("Vector store connection string not found"); 
    builder.Services.AddSqliteCollection<string, IcmChunk>("data-ice-chunks", sqlConnectionString);   
    
    builder
        .AddOllamaApiClient("chat", configureSettings: s =>
        {
            s.DisableTracing = true;
        })
        .AddChatClient()
        .UseFunctionInvocation()
        .UseMeteredDistributedCache()
        .UseConcurrencyLimit(rateLimits) // after the cache: cache hits never wait for a model slot
        .UseOpenTelemetry(configure: c => c.EnableSensitiveData = builder.Environment.IsDevelopment());
}
else
{
    scoreKind = VectorScoreKind.AzureSearchCosine;
    // Must be the same model and dimensions the IngestionService indexed with (see IcmChunk).
    builder.AddAzureEmbeddingsClient("foundry")
        .AddEmbeddingGenerator(IcmChunk.AzureEmbeddingDeployment)
        .ConfigureOptions(o => o.Dimensions ??= IcmChunk.EmbeddingDimensions)
        .UseOpenTelemetry(configure: c => c.EnableSensitiveData = builder.Environment.IsDevelopment());

    builder.AddAzureSearchClient("azure-search");
    builder.Services.AddAzureSearchCollection("data-ice-chunks").AddOpenTelemetry();
    builder.AddAzureChatCompletionsClient("foundry")
        .AddChatClient("gpt-5.2-chat")
        .UseFunctionInvocation()
        .UseMeteredDistributedCache()
        .UseConcurrencyLimit(rateLimits) // after the cache: cache hits never wait for a model slot
        .UseOpenTelemetry(configure: c => c.EnableSensitiveData = builder.Environment.IsDevelopment());
}

builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter())); // "High", not 3
// Server-sent events (TypedResults) serialize with the minimal-API JSON options, not MVC's: same enum format.
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
// Errors become RFC 7807 ProblemDetails (with traceId); exception details never reach the client.
builder.Services.AddProblemDetails();
builder.Services.AddChatRateLimiting(rateLimits);
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddOllamaResilienceHandler();
builder.Services.AddSingleton(_ => new IncidentCatalog(Path.Combine(AppContext.BaseDirectory, "Data", "incidents.json")));
var retrievalOptions = (builder.Configuration.GetSection("Retrieval").Get<RetrievalOptions>() ?? new RetrievalOptions())
    with { ScoreKind = scoreKind };
builder.Services.AddSingleton(retrievalOptions);
builder.Services.AddSingleton<IIncidentRetriever, IncidentRetriever>();
builder.Services.AddSingleton<ChatMetrics>();
builder.Services.AddSingleton<IConversationStore, DistributedConversationStore>();
builder.Services.AddSingleton<IcmAssistant>();
builder.Services.AddSingleton<SymptomSplitter>();
builder.Services.AddSingleton<IncidentInvestigator>();

var app = builder.Build();

// Unhandled exceptions: logged by the handler, client gets a generic 500 ProblemDetails.
app.UseExceptionHandler();
app.UseStatusCodePages();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUi(options =>
    {
        options.DocumentPath = "/openapi/v1.json";
    });
}

var catalog = app.Services.GetRequiredService<IncidentCatalog>();
app.Logger.LogInformation("Loaded {IncidentCount} incidents from catalog", catalog.Count);

app.UseHttpsRedirection();

app.UseAuthorization();

// After the exception handler, before endpoints: rejected requests never reach the controller.
app.UseForwardedClientAddress(); // before the limiter: it partitions by client IP
app.UseRateLimiter();

app.MapControllers();

app.Run();