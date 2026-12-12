using Amazon.S3;
using Amazon.S3.Model;

using DocDrop.Api.Configuration;

using Microsoft.Extensions.Options;

namespace DocDrop.Api.Documents;

public interface IUploadUrlIssuer
{
    Task<IssuedUpload> IssueAsync(string objectKey, string contentType, CancellationToken cancellationToken);
}

public sealed record IssuedUpload(Uri Url, DateTimeOffset ExpiresAt);

/// <summary>
/// Issues a presigned PUT for exactly one object key under the caller's prefix. The URL is the only
/// write capability the browser ever receives: it is temporary, bound to one key and one content type,
/// and issued only to an authenticated owner. The bucket itself accepts no anonymous writes.
/// </summary>
public sealed class S3UploadUrlIssuer(IAmazonS3 s3, IOptions<StorageOptions> options, TimeProvider timeProvider) : IUploadUrlIssuer
{
    public async Task<IssuedUpload> IssueAsync(string objectKey, string contentType, CancellationToken cancellationToken)
    {
        var expiresAt = timeProvider.GetUtcNow().Add(options.Value.UploadUrlLifetime);

        var request = new GetPreSignedUrlRequest
        {
            BucketName = options.Value.BucketName,
            Key = objectKey,
            Verb = HttpVerb.PUT,
            ContentType = contentType,
            Expires = expiresAt.UtcDateTime,

            // The SDK presigns HTTPS URLs unless told otherwise, even for an http:// endpoint override (local emulator).
            Protocol = options.Value.ServiceUrl?.Scheme == Uri.UriSchemeHttp ? Protocol.HTTP : Protocol.HTTPS,
        };

        var url = await s3.GetPreSignedURLAsync(request);

        return new IssuedUpload(new Uri(url), expiresAt);
    }
}

public static class StorageServiceCollectionExtensions
{
    public static IServiceCollection AddDocumentStorage(this IServiceCollection services)
    {
        services.AddSingleton<IAmazonS3>(sp =>
        {
            var storage = sp.GetRequiredService<IOptions<StorageOptions>>().Value;
            var config = new AmazonS3Config { ForcePathStyle = storage.ForcePathStyle };

            if (storage.ServiceUrl is not null)
            {
                config.ServiceURL = storage.ServiceUrl.ToString();
            }

            return new AmazonS3Client(config);
        });

        services.AddSingleton<IUploadUrlIssuer, S3UploadUrlIssuer>();

        return services;
    }
}
