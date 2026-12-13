using DocDrop.Documents;
using DocDrop.Documents.Persistence;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DocDrop.Database.Tests;

/// <summary>The EF document store against a migrated PostgreSQL database.</summary>
[Category("PostgreSQL")]
public class DocumentStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private string connectionString = null!;
    private ServiceProvider services = null!;
    private FixedTimeProvider clock = null!;

    [SetUp]
    public async Task CreateDatabaseAsync()
    {
        connectionString = await PostgresServer.CreateDatabaseAsync();
        await using (var context = PostgresServer.CreateContext(connectionString))
        {
            await new DataMigrator.DatabaseMigrator(
                context,
                new DataMigrator.LegacySchemaAdoption(context, Microsoft.Extensions.Logging.Abstractions.NullLogger<DataMigrator.LegacySchemaAdoption>.Instance),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<DataMigrator.DatabaseMigrator>.Instance).MigrateAsync(CancellationToken.None);
        }

        // The registration the API and the processor use.
        clock = new FixedTimeProvider(Now);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Documents"] = connectionString })
            .Build();
        services = new ServiceCollection()
            .AddSingleton<TimeProvider>(clock)
            .AddDocumentStore(configuration)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    [TearDown]
    public async Task DisposeAsync() => await services.DisposeAsync();

    /// <summary>A fresh scope per operation, as in a request or an S3 record: nothing is served from a tracker.</summary>
    private async Task<T> InScopeAsync<T>(Func<IDocumentStore, Task<T>> action)
    {
        await using var scope = services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IDocumentStore>());
    }

    private static Document NewDocument(string owner, DateTimeOffset createdAt, string fileName = "report.pdf") =>
        new(Guid.NewGuid(), owner, fileName, "application/pdf", DocumentStatus.PendingUpload, null, null, null, createdAt, createdAt);

    [Test]
    public async Task A_created_document_is_read_back_unchanged()
    {
        var document = NewDocument("alice", Now) with { SizeBytes = 2048, Sha256 = "abc", StatusReason = "reason" };

        await InScopeAsync(async store => { await store.CreateAsync(document, CancellationToken.None); return 0; });
        var found = await InScopeAsync(store => store.FindAsync(document.Id, CancellationToken.None));

        Assert.That(found, Is.EqualTo(document));
    }

    [Test]
    public async Task Status_is_stored_by_name()
    {
        var document = NewDocument("alice", Now);
        await InScopeAsync(async store => { await store.CreateAsync(document, CancellationToken.None); return 0; });

        Assert.That(await PostgresServer.ScalarAsync<string>(connectionString, $"SELECT status FROM documents WHERE id = '{document.Id}'"), Is.EqualTo("PendingUpload"));
    }

    [Test]
    public async Task An_unknown_document_is_not_found()
    {
        Assert.That(await InScopeAsync(store => store.FindAsync(Guid.NewGuid(), CancellationToken.None)), Is.Null);
    }

    [Test]
    public async Task Listing_returns_the_owners_latest_100_documents_newest_first()
    {
        var alice = Enumerable.Range(0, 105).Select(i => NewDocument("alice", Now.AddMinutes(i), $"{i:D3}.pdf")).ToList();
        await InScopeAsync(async store =>
        {
            foreach (var document in alice.OrderBy(_ => Guid.NewGuid()).Append(NewDocument("bob", Now.AddDays(1))))
            {
                await store.CreateAsync(document, CancellationToken.None);
            }

            return 0;
        });

        var listed = await InScopeAsync(store => store.ListByOwnerAsync("alice", CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(listed, Has.Count.EqualTo(EfDocumentStore.ListLimit));
            Assert.That(listed.Select(d => d.OwnerId), Is.All.EqualTo("alice"));
            Assert.That(listed.Select(d => d.FileName), Is.EqualTo(alice.OrderByDescending(d => d.CreatedAt).Take(100).Select(d => d.FileName)));
        });
    }

    [Test]
    public async Task Status_updates_only_apply_to_the_owners_document()
    {
        var document = NewDocument("alice", Now);
        await InScopeAsync(async store => { await store.CreateAsync(document, CancellationToken.None); return 0; });

        var byMallory = await InScopeAsync(store => store.UpdateStatusAsync(new(document.Id, "mallory", DocumentStatus.Processed), CancellationToken.None));
        var unknown = await InScopeAsync(store => store.UpdateStatusAsync(new(Guid.NewGuid(), "alice", DocumentStatus.Processed), CancellationToken.None));
        var stored = await InScopeAsync(store => store.FindAsync(document.Id, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(byMallory, Is.False);
            Assert.That(unknown, Is.False);
            Assert.That(stored, Is.EqualTo(document));
        });
    }

    [Test]
    public async Task Status_updates_keep_size_and_hash_when_not_given_and_replace_the_reason()
    {
        var document = NewDocument("alice", Now);
        await InScopeAsync(async store => { await store.CreateAsync(document, CancellationToken.None); return 0; });

        clock.Now = Now.AddMinutes(1);
        var processing = await InScopeAsync(store => store.UpdateStatusAsync(
            new(document.Id, "alice", DocumentStatus.Rejected, SizeBytes: 4096, Sha256: "abc", StatusReason: "too large"), CancellationToken.None));
        var afterFirst = await InScopeAsync(store => store.FindAsync(document.Id, CancellationToken.None));

        clock.Now = Now.AddMinutes(2);
        var processed = await InScopeAsync(store => store.UpdateStatusAsync(new(document.Id, "alice", DocumentStatus.Processed), CancellationToken.None));
        var afterSecond = await InScopeAsync(store => store.FindAsync(document.Id, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(processing && processed, Is.True);
            Assert.That(afterFirst, Is.EqualTo(document with
            {
                Status = DocumentStatus.Rejected, SizeBytes = 4096, Sha256 = "abc", StatusReason = "too large", UpdatedAt = Now.AddMinutes(1),
            }));
            Assert.That(afterSecond, Is.EqualTo(document with
            {
                Status = DocumentStatus.Processed, SizeBytes = 4096, Sha256 = "abc", StatusReason = null, UpdatedAt = Now.AddMinutes(2),
            }), "null size and hash keep the stored values; a null reason clears it");
        });
    }

    [Test]
    public async Task Concurrent_scopes_use_separate_contexts()
    {
        var documents = Enumerable.Range(0, 20).Select(i => NewDocument("alice", Now.AddSeconds(i))).ToList();

        await Task.WhenAll(documents.Select(document => InScopeAsync(async store =>
        {
            await store.CreateAsync(document, CancellationToken.None);
            return await store.UpdateStatusAsync(new(document.Id, "alice", DocumentStatus.Processing), CancellationToken.None);
        })));

        var listed = await InScopeAsync(store => store.ListByOwnerAsync("alice", CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(listed, Has.Count.EqualTo(20));
            Assert.That(listed.Select(d => d.Status), Is.All.EqualTo(DocumentStatus.Processing));
        });
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
