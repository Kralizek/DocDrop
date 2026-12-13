using DocDrop.Documents;

using ContractStatus = DocDrop.Api.Openapi.Contracts.DocumentStatus;
using DocumentResponse = DocDrop.Api.Openapi.Contracts.DocumentResponse;

namespace DocDrop.Api.Documents;

/// <summary>Maps the domain model to the contract types generated from <c>openapi.yaml</c>.</summary>
public static class DocumentContracts
{
    public static DocumentResponse ToResponse(this Document document) => new()
    {
        Id = document.Id,
        FileName = document.FileName,
        ContentType = document.ContentType,
        Status = document.Status.ToContract(),
        SizeBytes = document.SizeBytes,
        Sha256 = document.Sha256,
        StatusReason = document.StatusReason,
        CreatedAt = document.CreatedAt,
        UpdatedAt = document.UpdatedAt,
    };

    public static ContractStatus ToContract(this DocumentStatus status) => status switch
    {
        DocumentStatus.PendingUpload => ContractStatus.PendingUpload,
        DocumentStatus.Processing => ContractStatus.Processing,
        DocumentStatus.Processed => ContractStatus.Processed,
        DocumentStatus.Rejected => ContractStatus.Rejected,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "The contract does not define this status."),
    };
}
