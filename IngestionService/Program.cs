using System.Diagnostics;
using IngestionService;
using Microsoft.Extensions.AI;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();

builder
    .AddOllamaApiClient("embeddings")
    .AddEmbeddingGenerator()
    .UseOpenTelemetry(configure: c => c.EnableSensitiveData = builder.Environment.IsDevelopment());

var connectionString = builder.Configuration.GetConnectionString("vector-store"); 
Console.WriteLine(connectionString);
builder.Services.AddSqliteVectorStore(_ => connectionString ?? throw new InvalidOperationException("ConnectionString not found"));
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();