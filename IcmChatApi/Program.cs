using IcmChatApi.Extensions;
using IcmChatApi.Models;
using Microsoft.Extensions.AI;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.AddServiceDefaults();
var sqlConnectionString = builder.Configuration.GetConnectionString("vector-store") ?? throw new InvalidOperationException("Vector store connection string not found"); 
builder.Services.AddSqliteCollection<string, IcmChunk>("data-ice-chunks", sqlConnectionString);
builder.AddOllamaApiClient("chat").AddChatClient().UseFunctionInvocation();
builder.AddOllamaApiClient("embeddings").AddEmbeddingGenerator();

builder.Services.AddControllers();
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddOllamaResilienceHandler();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUi(options =>
    {
        options.DocumentPath = "/openapi/v1.json";
    });
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();