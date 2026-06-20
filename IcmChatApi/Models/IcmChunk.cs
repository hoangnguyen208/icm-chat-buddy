using Microsoft.Extensions.VectorData;

namespace IcmChatApi.Models;

public class IcmChunk
{
    [VectorStoreKey]
    public required string Key { get; set; }
    [VectorStoreData]
    public required string Content { get; set; }
    [VectorStoreData]
    public string? Context { get; set; }
    [VectorStoreData]
    public required string DocumentId { get; set; }
    [VectorStoreVector(384, DistanceFunction = DistanceFunction.CosineDistance)] 
    public string? Embedding { get; }
}