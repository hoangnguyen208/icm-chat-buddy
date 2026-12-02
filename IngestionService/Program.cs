using System.Diagnostics;
using IngestionService;
using IngestionService.Extensions;
using Microsoft.Extensions.AI;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();

bool useAzure = builder.Configuration.GetValue<bool>("useAzure");
if (!useAzure)
{
    builder
        .AddOllamaApiClient("embeddings", configureSettings: s =>
        {
            s.DisableTracing = true;
        })
        .AddEmbeddingGenerator()
        .UseOpenTelemetry(configure: c => c.EnableSensitiveData = builder.Environment.IsDevelopment());

    var connectionString = builder.Configuration.GetConnectionString("vector-store");
    builder.Services.AddSqliteVectorStore(_ => connectionString ?? throw new InvalidOperationException("ConnectionString not found"));
}
else
{
    // Must be the same model and dimensions the API queries with (IcmChatApi's IcmChunk).
    builder.AddAzureEmbeddingsClient("foundry")
        .AddEmbeddingGenerator(Worker.AzureEmbeddingDeployment)
        .ConfigureOptions(o => o.Dimensions ??= Worker.EmbeddingDimensions)
        .UseOpenTelemetry(configure: c => c.EnableSensitiveData = builder.Environment.IsDevelopment());

    builder.AddAzureSearchClient("azure-search");
    builder.Services.AddAzureSearchVectorStore();
}

builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();