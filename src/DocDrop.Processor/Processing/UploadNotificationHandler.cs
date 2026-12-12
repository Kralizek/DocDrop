using Amazon.Lambda.S3Events;

using Kralizek.Lambda;

namespace DocDrop.Processor.Processing;

/// <summary>Unwraps the S3 event carried by an SQS message and hands each record to the S3 record processor.</summary>
public sealed class UploadNotificationHandler(
    IRecordProcessor<S3Event.S3EventNotificationRecord, S3RecordResult, RecordContext> processor) : ISqsMessageHandler<S3Event>
{
    public async ValueTask<SqsRecordResult> HandleAsync(S3Event message, SqsMessageContext context, CancellationToken cancellationToken)
    {
        // s3:TestEvent messages (sent when the notification is configured) have no records.
        foreach (var record in message.Records ?? [])
        {
            await processor.ProcessAsync(record, context, cancellationToken);
        }

        return SqsRecordResult.Success;
    }
}
