using System.Security.Cryptography;

using Amazon.S3;

using DocDrop.Documents;
using DocDrop.Processor.Configuration;

using Kralizek.Lambda;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DocDrop.Processor.Processing;

/// <summary>Simulated processing: size check, SHA-256, optional scan, status update.</summary>
public sealed class DocumentUploadedHandler(
    IAmazonS3 s3,
    IDocumentStore store,
    IDocumentScanner scanner,
    IOptions<ProcessorStorageOptions> storage,
    IOptions<ProcessingOptions> processing,
    ILogger<DocumentUploadedHandler> logger) : IS3ObjectEventHandler
{
    public async ValueTask HandleAsync(S3ObjectEvent item, S3RecordContext context, CancellationToken cancellationToken)
    {
        if (!item.EventName.IsObjectCreated)
        {
            return;
        }

        if (item.Object.Bucket != storage.Value.BucketName)
        {
            logger.LogWarning("Ignoring event for unexpected bucket {Bucket}", item.Object.Bucket);
            return;
        }

        if (!DocumentObjectKey.TryParse(item.Object.Key, out var ownerId, out var documentId))
        {
            logger.LogWarning("Ignoring object with unexpected key {Key}", item.Object.Key);
            return;
        }

        // The owner comes from the key the API presigned, and must match the stored document.
        if (!await store.UpdateStatusAsync(new(documentId, ownerId, DocumentStatus.Processing), cancellationToken))
        {
            logger.LogWarning("No document {DocumentId} for owner {OwnerId}", documentId, ownerId);
            return;
        }

        using var response = await s3.GetObjectAsync(item.Object.Bucket, item.Object.Key, cancellationToken);
        var maxSize = processing.Value.MaxDocumentSizeBytes;

        // Check the response being read, not a separate HEAD that might describe an earlier upload.
        if (response.ContentLength <= 0 || response.ContentLength > maxSize)
        {
            await store.UpdateStatusAsync(
                new(documentId, ownerId, DocumentStatus.Rejected, SizeBytes: response.ContentLength, StatusReason: $"Documents must be between 1 and {maxSize} bytes."),
                cancellationToken);
            return;
        }

        using var buffer = new MemoryStream();
        await response.ResponseStream.CopyToAsync(buffer, cancellationToken);
        var content = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(content.Span));
        var rejection = await scanner.ScanAsync(content, cancellationToken);

        await store.UpdateStatusAsync(
            new(documentId, ownerId, rejection is null ? DocumentStatus.Processed : DocumentStatus.Rejected, buffer.Length, sha256, rejection),
            cancellationToken);

        logger.LogInformation("Document {DocumentId} processed with status {Status}", documentId, rejection is null ? "Processed" : "Rejected");
    }
}
