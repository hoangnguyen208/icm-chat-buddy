using System.Diagnostics;
using IngestionService;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();

builder.AddOllamaApiClient("embeddings").AddEmbeddingGenerator();

var connectionString = builder.Configuration.GetConnectionString("vector-store"); 
Console.WriteLine(connectionString);
builder.Services.AddSqliteVectorStore(_ => connectionString ?? throw new InvalidOperationException("ConnectionString not found"));
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();