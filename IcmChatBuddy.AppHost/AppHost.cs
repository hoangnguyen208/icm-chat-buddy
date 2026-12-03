using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.VectorData;

var builder = DistributedApplication.CreateBuilder(args);

bool isDev = builder.Environment.IsDevelopment();
string useAzure = (!isDev).ToString();

string vectorFunction = isDev ? DistanceFunction.CosineDistance : DistanceFunction.CosineSimilarity;

var cache = builder.AddRedis("cache").WithDbGate();

IResourceBuilder<ProjectResource> api;
if (isDev)
{
    // Local models. Azure mode uses Foundry deployments instead and starts no Ollama container.
    var ollama = builder.AddOllama("ollama").WithDataVolume();
    var embeddings = ollama.AddModel("embeddings", "all-minilm");
    var vectorStore = builder.AddSqlite("vector-store");
    var chatModel = ollama.AddModel("chat", "llama3.2");
    
    api = builder.AddProject<Projects.IcmChatApi>("IcmChatApi")
        .WithReference(chatModel)
        .WithReference(vectorStore)
        .WithReference(embeddings)
        .WithReference(cache)
        .WithEnvironment("useAzure", useAzure)
        .WaitFor(chatModel)
        .WaitFor(vectorStore)
        .WaitFor(embeddings)
        .WaitFor(cache);

    builder.AddProject<Projects.IngestionService>("ingestionService")
        .WithReference(embeddings)
        .WithReference(vectorStore)
        .WithEnvironment("vectorFunction", vectorFunction)
        .WithEnvironment("useAzure", useAzure)
        .WaitFor(embeddings)
        .WaitFor(vectorStore);
}
else
{
    var existingAzureSeach = builder.AddParameter("existingAzureSearch");
    var existingFoundry = builder.AddParameter("existingFoundry");
    var existingIcmBuddyChatRg = builder.AddParameter("existingIcmBuddyChatRg");
    var azureSearch = builder.AddAzureSearch("azure-search").AsExisting(existingAzureSeach, existingIcmBuddyChatRg);
    var foundry = builder.AddAzureAIFoundry("foundry").AsExisting(existingFoundry, existingIcmBuddyChatRg);
    
    // Foundry serves both the chat model and the embedding model (deployments must exist; see README).
    api = builder.AddProject<Projects.IcmChatApi>("IcmChatApi")
        .WithReference(foundry)
        .WithReference(cache)
        .WithReference(azureSearch)
        .WithEnvironment("useAzure", useAzure)
        .WaitFor(foundry)
        .WaitFor(cache)
        .WaitFor(azureSearch);

    builder.AddProject<Projects.IngestionService>("ingestionService")
        .WithReference(foundry)
        .WithReference(azureSearch)
        .WithEnvironment("vectorFunction", vectorFunction)
        .WithEnvironment("useAzure", useAzure)
        .WaitFor(foundry)
        .WaitFor(azureSearch);
}

// The chat UI: calls the API through service discovery; the only resource meant to be opened in a browser.
builder.AddProject<Projects.IcmChatBuddy_Web>("web")
    .WithReference(api)
    .WaitFor(api)
    .WithExternalHttpEndpoints();

// builder.AddContainer("open-webui", "ghcr.io/open-webui/open-webui", "main")
//     .WithHttpEndpoint(targetPort: 8080, name: "http")
//     .WithContainerRuntimeArgs("-p", "3000:8080")
//     .WithVolume("open-webui-data", "/app/backend/data")
//     .WithEnvironment("HF_TOKEN", builder.AddParameter("hfToken", secret: true))
//     .WithEnvironment("OLLAMA_BASE_URL", ollama.GetEndpoint("http"))
//     .WithLifetime(ContainerLifetime.Persistent)
//     .WaitFor(ollama);

builder.Build().Run();