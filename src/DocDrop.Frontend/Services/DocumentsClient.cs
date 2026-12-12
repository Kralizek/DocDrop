using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace DocDrop.Frontend.Services;

public sealed record DocumentDto(
    Guid Id,
    string FileName,
    string ContentType,
    string Status,
    long? SizeBytes,
    string? Sha256,
    string? StatusReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CreateDocumentRequest(string FileName, string ContentType, long SizeBytes);

public sealed record CreateDocumentResponse(DocumentDto Document, Uri UploadUrl, DateTimeOffset UploadUrlExpiresAt);

public sealed record ShareLinkResponse(Uri Url, DateTimeOffset ExpiresAt);

public sealed class DocumentsClient(IHttpClientFactory httpClientFactory)
{
    public const string ApiClient = "api";
    public const string UploadClient = "uploads";

    private HttpClient Api => httpClientFactory.CreateClient(ApiClient);

    public async Task<IReadOnlyList<DocumentDto>> ListAsync(CancellationToken cancellationToken = default) =>
        await Api.GetFromJsonAsync<DocumentDto[]>("api/documents", cancellationToken) ?? [];

    public async Task<ShareLinkResponse?> ShareAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var response = await Api.PostAsync($"api/documents/{id}/share", null, cancellationToken);
        return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<ShareLinkResponse>(cancellationToken) : null;
    }

    /// <summary>
    /// Asks the API for a presigned URL bound to one object key, then uploads straight to S3.
    /// The upload request carries no bearer token: the presigned URL is the only credential.
    /// </summary>
    public async Task<DocumentDto> UploadAsync(string fileName, string contentType, long size, Stream content, CancellationToken cancellationToken = default)
    {
        using var createResponse = await Api.PostAsJsonAsync("api/documents", new CreateDocumentRequest(fileName, contentType, size), cancellationToken);
        createResponse.EnsureSuccessStatusCode();

        var created = await createResponse.Content.ReadFromJsonAsync<CreateDocumentResponse>(cancellationToken)
                      ?? throw new InvalidOperationException("The API returned no upload URL.");

        using var body = new StreamContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue(contentType);

        using var uploadResponse = await httpClientFactory.CreateClient(UploadClient).PutAsync(created.UploadUrl, body, cancellationToken);
        uploadResponse.EnsureSuccessStatusCode();

        return created.Document;
    }
}
