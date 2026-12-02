using Microsoft.Extensions.AI;
using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.DataIngestion.Chunkers;
using Microsoft.Extensions.VectorData;
using Microsoft.ML.Tokenizers;

namespace IngestionService;

/// <summary>
/// Ingests incident Markdown files into the vector store and picks up new or changed files while running.
/// Re-ingesting a file is safe: with IncrementalIngestion the writer replaces that document's existing chunks,
/// so no on-disk tracking file is needed. After a restart every file is re-ingested once (25 files: a few seconds).
/// </summary>
public sealed class Worker(
    ILoggerFactory loggerFactory,
    ILogger<Worker> logger,
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    VectorStore vectorStore,
    IConfiguration configuration) : BackgroundService
{
    private const string CollectionName = "data-ice-chunks";
    // Must match IcmChatApi's IcmChunk (see there). Changing either means deleting and re-indexing the collection.
    public const int EmbeddingDimensions = 384;
    public const string AzureEmbeddingDeployment = "text-embedding-3-small";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    // Last-write time of each file as it was when we last attempted it (succeeded or failed).
    // A file is (re)processed when it is new or its last-write time changed, so a failing file is
    // retried after it is edited rather than every poll.
    private readonly Dictionary<string, DateTime> _attempted = new(StringComparer.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Resolve from the output folder (files are copied there), not the process working directory.
        var dataset = new DirectoryInfo(Path.Combine(AppContext.BaseDirectory, "icm_incident_dataset"));
        var chunker = new SemanticSimilarityChunker(
            embeddingGenerator, new IngestionChunkerOptions(TiktokenTokenizer.CreateForModel("gpt-4o")));

        using var timer = new PeriodicTimer(PollInterval);
        do
        {
            var pending = dataset.EnumerateFiles("*.md")
                .Where(f => !_attempted.TryGetValue(f.FullName, out var seen) || seen != f.LastWriteTimeUtc)
                .ToList(); // materialize once: the file list must not change between logging, processing and bookkeeping

            if (pending.Count > 0)
            {
                await IngestAsync(pending, chunker, stoppingToken);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task IngestAsync(List<FileInfo> files, SemanticSimilarityChunker chunker, CancellationToken ct)
    {
        logger.LogInformation("Ingesting {FileCount} file(s): {Files}", files.Count, string.Join(", ", files.Select(f => f.Name)));

        using var writer = new VectorStoreWriter<string>(vectorStore, EmbeddingDimensions, new VectorStoreWriterOptions
        {
            CollectionName = CollectionName,
            DistanceFunction = configuration.GetValue<string>("vectorFunction"),
            IncrementalIngestion = true,
        });
        var pipeline = new IngestionPipeline<string>(new MarkdownReader(), chunker, writer, loggerFactory: loggerFactory);

        var byPath = files.ToDictionary(f => f.FullName, StringComparer.OrdinalIgnoreCase);
        int succeeded = 0, failed = 0;

        await foreach (var result in pipeline.ProcessAsync(files, ct))
        {
            if (byPath.TryGetValue(result.DocumentId, out var file))
            {
                _attempted[file.FullName] = file.LastWriteTimeUtc;
            }

            if (result.Succeeded)
            {
                succeeded++;
            }
            else
            {
                failed++;
                logger.LogError(result.Exception, "Failed to ingest {DocumentId}; will retry when the file changes", result.DocumentId);
            }
        }

        logger.LogInformation("Ingestion finished: {Succeeded} succeeded, {Failed} failed", succeeded, failed);
    }
}
