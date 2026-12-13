using Amazon.Lambda.Core;
using Amazon.Lambda.S3Events;
using Amazon.S3;

using DocDrop.Documents.Persistence;
using DocDrop.Processor.Configuration;
using DocDrop.Processor.Processing;

using Kralizek.Lambda;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.SystemTextJson.DefaultLambdaJsonSerializer))]

namespace DocDrop.Processor;

/// <summary>
/// Handler: DocDrop.Processor::DocDrop.Processor.Function::FunctionHandlerAsync.
/// S3 sends ObjectCreated notifications to SQS; each SQS message body is an S3 event.
/// Failed records are reported individually (ReportBatchItemFailures).
/// </summary>
public sealed class Function : SqsFunction<S3Event, UploadNotificationHandler>
{
    public Function()
    {
        // Essential settings are validated during initialization, so a misconfigured function fails its
        // cold start instead of failing every record. There is no generic host to honour ValidateOnStart.
        _ = ServiceProvider.GetRequiredService<IOptions<ProcessorStorageOptions>>().Value;
        _ = ServiceProvider.GetRequiredService<IOptions<ProcessingOptions>>().Value;
        _ = ServiceProvider.GetRequiredService<DbContextOptions<DocumentsDbContext>>();
    }

    protected override void ConfigureConfiguration(IConfigurationBuilder configuration) =>
        configuration.AddProcessorConfiguration();

    protected override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ProcessorStorageOptions>().Bind(configuration.GetSection(ProcessorStorageOptions.SectionName)).ValidateDataAnnotations();
        services.AddOptions<ProcessingOptions>().Bind(configuration.GetSection(ProcessingOptions.SectionName)).ValidateDataAnnotations();
        services.AddOptions<ScannerOptions>().Bind(configuration.GetSection(ScannerOptions.SectionName));

        services.AddSingleton(TimeProvider.System);
        // The template resolves the handler, and with it the store and a pooled DbContext, in a scope per S3
        // record, so records never share a context. The schema is the data migrator's job, never the function's.
        services.AddDocumentStore(configuration);

        services.AddSingleton<IAmazonS3>(sp =>
        {
            var storage = sp.GetRequiredService<IOptions<ProcessorStorageOptions>>().Value;
            var config = new AmazonS3Config { ForcePathStyle = storage.ForcePathStyle };

            if (storage.ServiceUrl is not null)
            {
                config.ServiceURL = storage.ServiceUrl.ToString();
            }

            return new AmazonS3Client(config);
        });

        services.AddSingleton<IDocumentScanner, SimulatedDocumentScanner>();
        services.AddS3ObjectEventProcessing<DocumentUploadedHandler>();
    }
}
