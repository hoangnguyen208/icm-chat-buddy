using System.Diagnostics;
using IngestionService;
using IngestionService.Extensions;
using Microsoft.Extensions.AI;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();

builder
    .AddOllamaApiClient("embeddings", configureSettings: s =>
    {
        s.DisableTracing = true;
    })
    .AddEmbeddingGenerator()
    .UseOpenTelemetry(configure: c => c.EnableSensitiveData = builder.Environment.IsDevelopment());
bool useAzure = builder.Configuration.GetValue<bool>("useAzure");
if (!useAzure)
{ 
    var connectionString = builder.Configuration.GetConnectionString("vector-store"); 
    builder.Services.AddSqliteVectorStore(_ => connectionString ?? throw new InvalidOperationException("ConnectionString not found"));   
}
else
{
    builder.AddAzureSearchClient("azure-search");
    builder.Services.AddAzureSearchVectorStore();   
}

builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();