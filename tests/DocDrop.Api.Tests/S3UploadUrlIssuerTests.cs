using Amazon.Runtime;
using Amazon.S3;

using DocDrop.Api.Configuration;
using DocDrop.Api.Documents;

using Microsoft.Extensions.Options;

namespace DocDrop.Api.Tests;

public class S3UploadUrlIssuerTests
{
    private static S3UploadUrlIssuer CreateIssuer(StorageOptions storage, out IAmazonS3 s3)
    {
        var config = new AmazonS3Config { ForcePathStyle = storage.ForcePathStyle, RegionEndpoint = Amazon.RegionEndpoint.USEast1 };
        if (storage.ServiceUrl is not null)
        {
            config.ServiceURL = storage.ServiceUrl.ToString();
        }

        s3 = new AmazonS3Client(new BasicAWSCredentials("test", "test"), config);
        return new S3UploadUrlIssuer(s3, Options.Create(storage), TimeProvider.System);
    }

    [Test]
    public async Task Upload_urls_target_one_object_with_a_short_lifetime()
    {
        var issuer = CreateIssuer(new StorageOptions { BucketName = "uploads", UploadUrlLifetime = TimeSpan.FromMinutes(5) }, out var s3);
        using var _ = s3;

        var issued = await issuer.IssueAsync("uploads/alice/doc", "application/pdf", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(issued.Url.Scheme, Is.EqualTo("https"));
            Assert.That(issued.Url.AbsolutePath, Does.EndWith("/uploads/alice/doc"));
            Assert.That(issued.Url.Query, Does.Contain("X-Amz-Expires=300"));
            Assert.That(issued.Url.Query, Does.Contain("content-type"), "the content type is part of the signature");
        });
    }

    [Test]
    public async Task Upload_urls_keep_the_scheme_of_a_local_endpoint()
    {
        // Regression: found by the browser test. The SDK presigned https:// URLs for an http:// emulator endpoint.
        var issuer = CreateIssuer(new StorageOptions
        {
            BucketName = "uploads",
            UploadUrlLifetime = TimeSpan.FromMinutes(5),
            ServiceUrl = new Uri("http://localhost:4566"),
            ForcePathStyle = true,
        }, out var s3);
        using var _ = s3;

        var issued = await issuer.IssueAsync("uploads/alice/doc", "text/plain", CancellationToken.None);

        Assert.That(issued.Url.GetLeftPart(UriPartial.Path), Is.EqualTo("http://localhost:4566/uploads/uploads/alice/doc"));
    }
}
