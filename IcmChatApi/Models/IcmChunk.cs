using System.Text.Json.Serialization;
using Microsoft.Extensions.VectorData;

namespace IcmChatApi.Models;

public class IcmChunk
{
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
    
    [VectorStoreVector(384, StorageName = "embedding")]
    [JsonPropertyName("embedding")]
    public float[]? Embedding { get; }
}