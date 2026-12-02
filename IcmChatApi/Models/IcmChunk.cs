using System.Text.Json.Serialization;
using Microsoft.Extensions.VectorData;

namespace IcmChatApi.Models;

public class IcmChunk
{
    /// <summary>
    /// Vector size of the index. Local: all-minilm (natively 384). Azure: text-embedding-3-small asked for 384
    /// instead of its native 1536 (text-embedding-3 models support shortened vectors), so both modes share one schema.
    /// Must match IngestionService's Worker. Changing the model or this size means deleting and re-indexing:
    /// vectors from different models or sizes are not comparable.
    /// </summary>
    public const int EmbeddingDimensions = 384;

    /// <summary>Azure AI Foundry deployment name of the embedding model; must match IngestionService.</summary>
    public const string AzureEmbeddingDeployment = "text-embedding-3-small";

    [VectorStoreKey(StorageName = "key")]
    [JsonPropertyName("key")]
    public required string Key { get; set; }
    
    [VectorStoreData(StorageName = "content")]
    [JsonPropertyName("content")]
    public required string Content { get; set; }
    
    [VectorStoreData(StorageName = "context")]
    [JsonPropertyName("context")]
    public string? Context { get; set; }
    
    [VectorStoreData(StorageName = "documentid")]
    [JsonPropertyName("documentid")]
    public required string DocumentId { get; set; }
    
    [VectorStoreVector(EmbeddingDimensions, StorageName = "embedding")]
    [JsonPropertyName("embedding")]
    public float[]? Embedding { get; }
}