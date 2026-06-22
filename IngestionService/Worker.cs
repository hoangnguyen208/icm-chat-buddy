using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DataIngestion;
using Microsoft.Extensions.DataIngestion.Chunkers;
using Microsoft.Extensions.VectorData;
using Microsoft.ML.Tokenizers;

namespace IngestionService;

public class Worker(
    ILoggerFactory loggerFactory, 
    ILogger<Worker> logger, 
    IEmbeddingGenerator<string, Embedding<float>> embeddingGenerator,
    VectorStore vectorStore,
    IConfiguration configuration
    ) : BackgroundService
{
    private const string TrackingFilePath = "tracking.txt";
    
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var directoryInfo = new DirectoryInfo("icm_incident_dataset");
        await File.Create(TrackingFilePath).DisposeAsync();
        while (!stoppingToken.IsCancellationRequested)
        {
            var processedFiles = (await  File.ReadAllLinesAsync(TrackingFilePath, stoppingToken)).ToHashSet();
            var filesToProcess = directoryInfo.EnumerateFiles("*.md")
                .Where(file => !processedFiles.Contains(file.FullName));
            
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("Worker running at: {time}", DateTimeOffset.Now);
                logger.LogInformation("Files to process: {files}", string.Join(", ", filesToProcess.Select(file => file.Name)));
            }
            
            using var vectorStoreWriter = new VectorStoreWriter<string>(vectorStore, 384, new VectorStoreWriterOptions
            {
                CollectionName = "data-ice-chunks",
                DistanceFunction = configuration.GetValue<string>("vectorFunction"),
                IncrementalIngestion =  true
            });

            var pipeline = new IngestionPipeline<string>(
                reader: new IcmReader(),
                chunker: new SemanticSimilarityChunker(embeddingGenerator, new IngestionChunkerOptions(TiktokenTokenizer.CreateForModel("gpt-4o"))),
                writer: vectorStoreWriter,
                loggerFactory: loggerFactory
            );

            await foreach (var result in pipeline.ProcessAsync(filesToProcess, stoppingToken))
            {
                if (!result.Succeeded)
                {
                    logger.LogError("Failed to process file: {file}", result.DocumentId);
                }
            }
            
            await File.AppendAllLinesAsync(TrackingFilePath, filesToProcess.Select(file => file.FullName), stoppingToken);

            await Task.Delay(1000, stoppingToken);
        }
    }
    
    public class IcmReader : IngestionDocumentReader
    {
        private readonly MarkdownReader _markdownReader = new();
        
        public override Task<IngestionDocument> ReadAsync(Stream source, string identifier, string mediaType,
            CancellationToken cancellationToken = new CancellationToken())
        {
            Debug.WriteLine(identifier);
            Debug.WriteLine(mediaType);
            return _markdownReader.ReadAsync(source, identifier, mediaType, cancellationToken);
        }
    }
}