using DocDrop.Api.Configuration;
using DocDrop.Api.Http;
using DocDrop.Api.Openapi.Contracts;
using DocDrop.Api.Openapi.Endpoints;
using DocDrop.Documents;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

using DocumentStatus = DocDrop.Documents.DocumentStatus;

namespace DocDrop.Api.Documents;

public sealed class CreateDocumentEndpoint(
    RequestContext context,
    IDocumentStore store,
    IUploadUrlIssuer uploads,
    IOptions<UploadPolicyOptions> policy,
    TimeProvider timeProvider) : CreateDocumentEndpointBase
{
    public override async Task<Results<Created<CreateDocumentResponse>, BadRequestProblem>> HandleAsync(
        CreateDocumentRequest request,
        CancellationToken cancellationToken)
    {
        // The upload policy is configuration-owned, so it is enforced here rather than declared in the contract.
        var errors = Validate(request, policy.Value);
        if (errors.Count > 0)
        {
            return new BadRequestProblem(context.ValidationProblem(errors));
        }

        var now = timeProvider.GetUtcNow();
        var document = new Document(
            Id: Guid.NewGuid(),
            OwnerId: context.OwnerId,
            FileName: Path.GetFileName(request.FileName),
            ContentType: request.ContentType,
            Status: DocumentStatus.PendingUpload,
            SizeBytes: null,
            Sha256: null,
            StatusReason: null,
            CreatedAt: now,
            UpdatedAt: now);

        await store.CreateAsync(document, cancellationToken);

        var upload = await uploads.IssueAsync(document.ObjectKey, document.ContentType, cancellationToken);

        return TypedResults.Created($"/api/documents/{document.Id}", new CreateDocumentResponse
        {
            Document = document.ToResponse(),
            UploadUrl = upload.Url.OriginalString,
            UploadUrlExpiresAt = upload.ExpiresAt,
        });
    }

    private static Dictionary<string, string[]> Validate(CreateDocumentRequest request, UploadPolicyOptions policy)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(Path.GetFileName(request.FileName)))
        {
            errors[nameof(request.FileName)] = ["A file name is required."];
        }

        if (!policy.AllowedContentTypes.Contains(request.ContentType, StringComparer.OrdinalIgnoreCase))
        {
            errors[nameof(request.ContentType)] = [$"Allowed content types: {string.Join(", ", policy.AllowedContentTypes)}."];
        }

        if (request.SizeBytes <= 0 || request.SizeBytes > policy.MaxDocumentSizeBytes)
        {
            errors[nameof(request.SizeBytes)] = [$"Documents must be between 1 and {policy.MaxDocumentSizeBytes} bytes."];
        }

        return errors;
    }
}
