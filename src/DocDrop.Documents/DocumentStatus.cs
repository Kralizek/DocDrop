namespace DocDrop.Documents;

public enum DocumentStatus
{
    /// <summary>The API issued an upload URL; the browser has not uploaded the object yet (or the event has not arrived).</summary>
    PendingUpload,

    /// <summary>The processor picked up the S3 event and is working on the document.</summary>
    Processing,

    /// <summary>Simulated processing completed.</summary>
    Processed,

    /// <summary>The processor refused the document (for example, it exceeds the configured size limit).</summary>
    Rejected,
}
