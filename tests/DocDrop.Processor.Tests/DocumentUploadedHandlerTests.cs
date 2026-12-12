using System.Text;

using Amazon.S3;
using Amazon.S3.Model;

using DocDrop.Documents;
using DocDrop.Processor.Configuration;
using DocDrop.Processor.Processing;

using FakeItEasy;

using Kralizek.Lambda;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DocDrop.Processor.Tests;

public class DocumentUploadedHandlerTests
{
    private const string Bucket = "docdrop-test-uploads";
    private static readonly Guid DocumentId = Guid.Parse("8a3c1d9e-4b6f-4d66-8b52-1e1f9c4a9b22");

    private IAmazonS3 s3 = null!;
    private IDocumentStore store = null!;
    private List<DocumentStatusUpdate> updates = null!;

    [SetUp]
    public void SetUp()
    {
        s3 = A.Fake<IAmazonS3>();
        store = A.Fake<IDocumentStore>();
        updates = [];

        A.CallTo(() => store.UpdateStatusAsync(A<DocumentStatusUpdate>._, A<CancellationToken>._))
            .Invokes((DocumentStatusUpdate update, CancellationToken _) => updates.Add(update))
            .Returns(true);
    }

    [TearDown]
    public void TearDown() => s3.Dispose();

    private void GivenObject(byte[] content)
    {
        A.CallTo(() => s3.GetObjectAsync(Bucket, A<string>._, A<CancellationToken>._))
            .ReturnsLazily(() => new GetObjectResponse { ContentLength = content.Length, ResponseStream = new MemoryStream(content) });
    }

    private DocumentUploadedHandler CreateHandler(long maxSize = 1024, ScannerOptions? scanner = null) => new(
        s3,
        store,
        new SimulatedDocumentScanner(Options.Create(scanner ?? new ScannerOptions())),
        Options.Create(new ProcessorStorageOptions { BucketName = Bucket }),
        Options.Create(new ProcessingOptions { MaxDocumentSizeBytes = maxSize }),
        NullLogger<DocumentUploadedHandler>.Instance);

    private static S3ObjectEvent Created(string key, string bucket = Bucket) =>
        new(new S3ObjectReference(bucket, key, null), S3EventName.ObjectCreatedPut, DateTimeOffset.UtcNow, null);

    private static readonly string Key = DocumentObjectKey.Format("alice", DocumentId);

    [Test]
    public async Task Processes_a_document_and_records_its_hash()
    {
        GivenObject(Encoding.UTF8.GetBytes("hello docdrop\n"));

        await CreateHandler().HandleAsync(Created(Key), null!, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(updates.Select(u => u.Status), Is.EqualTo(new[] { DocumentStatus.Processing, DocumentStatus.Processed }));
            Assert.That(updates[^1].Sha256, Is.EqualTo("ca54cae7255ee9fc6d598a15ec15c04c7397c273f9d40255d1f97097fa107f09"));
            Assert.That(updates.All(u => u.OwnerId == "alice" && u.Id == DocumentId));
        });
    }

    [TestCase(0)]
    [TestCase(2048)]
    public async Task Rejects_out_of_range_objects_without_buffering_their_bodies(int size)
    {
        using var response = new GetObjectResponse { ContentLength = size, ResponseStream = Stream.Null };
        A.CallTo(() => s3.GetObjectAsync(Bucket, Key, A<CancellationToken>._)).Returns(response);

        await CreateHandler(maxSize: 1024).HandleAsync(Created(Key), null!, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(updates[^1].Status, Is.EqualTo(DocumentStatus.Rejected));
            Assert.That(updates[^1].SizeBytes, Is.EqualTo(size));
            Assert.That(updates[^1].Sha256, Is.Null);
        });
    }

    [Test]
    public async Task Ignores_events_from_other_buckets()
    {
        await CreateHandler().HandleAsync(Created(Key, bucket: "someone-elses-bucket"), null!, CancellationToken.None);

        Assert.That(updates, Is.Empty);
    }

    [Test]
    public async Task Ignores_keys_outside_the_upload_contract()
    {
        await CreateHandler().HandleAsync(Created("elsewhere/file.txt"), null!, CancellationToken.None);

        Assert.That(updates, Is.Empty);
    }

    [Test]
    public async Task Stops_when_no_document_matches_the_owner_in_the_key()
    {
        A.CallTo(() => store.UpdateStatusAsync(A<DocumentStatusUpdate>._, A<CancellationToken>._)).Returns(false);

        await CreateHandler().HandleAsync(Created(Key), null!, CancellationToken.None);

        A.CallTo(() => s3.GetObjectAsync(A<string>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task Scanner_rejects_the_test_signature()
    {
        GivenObject(Encoding.ASCII.GetBytes("X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*"));

        await CreateHandler(scanner: new ScannerOptions { Enabled = true, ApiKey = "key" }).HandleAsync(Created(Key), null!, CancellationToken.None);

        Assert.That(updates[^1].Status, Is.EqualTo(DocumentStatus.Rejected));
    }

    [Test]
    public void Enabled_scanner_without_credential_fails_the_record()
    {
        GivenObject(Encoding.UTF8.GetBytes("hello"));

        Assert.That(
            async () => await CreateHandler(scanner: new ScannerOptions { Enabled = true }).HandleAsync(Created(Key), null!, CancellationToken.None),
            Throws.InvalidOperationException);
    }
}
