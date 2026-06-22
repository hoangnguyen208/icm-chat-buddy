using Azure.Search.Documents.Indexes;
using IcmChatApi.Models;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using Microsoft.SemanticKernel.Connectors.AzureAISearch;

namespace IcmChatApi.Extensions;

public static class AzureSearchCollectionExtension
{
    public static IServiceCollection AddAzureSearchCollection(this IServiceCollection services, string name)
    {
        services.AddSingleton<VectorStoreCollection<string, IcmChunk>>(sp =>
        {
            var indexClient = sp.GetRequiredService<SearchIndexClient>();
            return new AzureAISearchCollection<string, IcmChunk>(indexClient, name, new AzureAISearchCollectionOptions
            {
                EmbeddingGenerator = sp.GetRequiredService<IEmbeddingGenerator>()
            });
        });
        return services;
    }
}