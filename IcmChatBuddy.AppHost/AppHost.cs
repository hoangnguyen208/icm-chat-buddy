var builder = DistributedApplication.CreateBuilder(args);

var ollama = builder.AddOllama("ollama").WithDataVolume();
var chatModel = ollama.AddModel("chat", "llama3.2");
var embeddings = ollama.AddModel("embeddings", "all-minilm");

var vectorStore = builder.AddSqlite("vector-store");

var cache = builder.AddRedis("cache").WithDbGate();

// builder.AddContainer("open-webui", "ghcr.io/open-webui/open-webui", "main")
//     .WithHttpEndpoint(targetPort: 8080, name: "http")
//     .WithContainerRuntimeArgs("-p", "3000:8080")
//     .WithVolume("open-webui-data", "/app/backend/data")
//     .WithEnvironment("HF_TOKEN", builder.AddParameter("hfToken", secret: true))
//     .WithEnvironment("OLLAMA_BASE_URL", ollama.GetEndpoint("http"))
//     .WithLifetime(ContainerLifetime.Persistent)
//     .WaitFor(ollama);

builder.AddProject<Projects.IcmChatApi>("IcmChatApi")
    .WithReference(chatModel)
    .WithReference(vectorStore)
    .WithReference(embeddings)
    .WithReference(cache)
    .WaitFor(chatModel)
    .WaitFor(vectorStore)
    .WaitFor(embeddings)
    .WaitFor(cache);

builder.AddProject<Projects.IngestionService>("ingestionService")
    .WithReference(embeddings)
    .WithReference(vectorStore)
    .WaitFor(embeddings)
    .WaitFor(vectorStore);

builder.Build().Run();