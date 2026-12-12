using System.Security.Claims;

using DocDrop.Api.Authentication;
using DocDrop.Api.Configuration;
using DocDrop.Documents;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace DocDrop.Api.Documents;

public sealed record CreateDocumentRequest(string FileName, string ContentType, long SizeBytes);

public sealed record CreateDocumentResponse(DocumentResponse Document, Uri UploadUrl, DateTimeOffset UploadUrlExpiresAt);

public sealed record DocumentResponse(
    Guid Id,
    string FileName,
    string ContentType,
    string Status,
    long? SizeBytes,
    string? Sha256,
    string? StatusReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static DocumentResponse From(Document document) => new(
        document.Id,
        document.FileName,
        document.ContentType,
        document.Status.ToString(),
        document.SizeBytes,
        document.Sha256,
        document.StatusReason,
        document.CreatedAt,
        document.UpdatedAt);
}

public static class DocumentEndpoints
{
    public static RouteGroupBuilder MapDocumentEndpoints(this RouteGroupBuilder api)
    {
        var documents = api.MapGroup("/documents").RequireAuthorization(CognitoAuthentication.DocumentOwnerPolicy);

        documents.MapPost("/", CreateAsync);
        documents.MapGet("/", ListAsync);
        documents.MapGet("/{id:guid}", GetAsync);

        return api;
    }

    internal static async Task<Results<Created<CreateDocumentResponse>, ValidationProblem>> CreateAsync(
        CreateDocumentRequest request,
        ClaimsPrincipal user,
        IDocumentStore store,
        IUploadUrlIssuer uploads,
        IOptions<UploadPolicyOptions> policy,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var errors = Validate(request, policy.Value);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var now = timeProvider.GetUtcNow();
        var document = new Document(
            Id: Guid.NewGuid(),
            OwnerId: user.GetOwnerId(),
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

        return TypedResults.Created(
            $"/api/documents/{document.Id}",
            new CreateDocumentResponse(DocumentResponse.From(document), upload.Url, upload.ExpiresAt));
    }

    internal static async Task<Ok<DocumentResponse[]>> ListAsync(ClaimsPrincipal user, IDocumentStore store, CancellationToken cancellationToken)
    {
        var documents = await store.ListByOwnerAsync(user.GetOwnerId(), cancellationToken);
        return TypedResults.Ok(documents.Select(DocumentResponse.From).ToArray());
    }

    internal static async Task<Results<Ok<DocumentResponse>, NotFound>> GetAsync(Guid id, ClaimsPrincipal user, IDocumentStore store, CancellationToken cancellationToken)
    {
        var document = await store.FindAsync(id, cancellationToken);

        // Someone else's document is indistinguishable from a missing one.
        return document is not null && document.OwnerId == user.GetOwnerId()
            ? TypedResults.Ok(DocumentResponse.From(document))
            : TypedResults.NotFound();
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
