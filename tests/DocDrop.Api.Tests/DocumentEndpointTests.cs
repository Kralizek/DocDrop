using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;

using DocDrop.Api.Openapi.Contracts;

namespace DocDrop.Api.Tests;

public class DocumentEndpointTests
{
    private static CreateDocumentRequest Valid() => new() { FileName = "report.pdf", ContentType = "application/pdf", SizeBytes = 1024 };

    [Test]
    public async Task Health_is_anonymous()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClient().GetAsync(new Uri("/api/health", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task Uploads_require_authentication()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor(subject: null).PostAsJsonAsync("/api/documents", Valid());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Tokens_issued_to_another_app_client_are_rejected()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice", clientId: "some-other-client").PostAsJsonAsync("/api/documents", Valid());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Id_tokens_are_rejected()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice", tokenUse: "id").PostAsJsonAsync("/api/documents", Valid());

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Upload_url_is_scoped_to_the_callers_prefix()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents", Valid());
        var created = await response.Content.ReadFromJsonAsync<CreateDocumentResponse>();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(new Uri(created!.UploadUrl).AbsolutePath, Is.EqualTo($"/uploads/alice/{created.Document.Id}"));
            Assert.That(created.Document.Status, Is.EqualTo(DocumentStatus.PendingUpload));
        });
    }

    [Test]
    public async Task Owner_comes_from_the_token_not_the_request()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents", Valid());
        var created = await response.Content.ReadFromJsonAsync<CreateDocumentResponse>();

        var stored = await factory.Store.FindAsync(created!.Document.Id, CancellationToken.None);
        Assert.That(stored!.OwnerId, Is.EqualTo("alice"));
    }

    [Test]
    public async Task Documents_of_other_users_are_not_found()
    {
        await using var factory = new ApiFactory();
        var created = await (await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents", Valid())).Content.ReadFromJsonAsync<CreateDocumentResponse>();

        var response = await factory.CreateClientFor("mallory").GetAsync(new Uri($"/api/documents/{created!.Document.Id}", UriKind.Relative));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Listing_only_returns_own_documents()
    {
        await using var factory = new ApiFactory();
        await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents", Valid());
        await factory.CreateClientFor("bob").PostAsJsonAsync("/api/documents", Valid());

        var documents = await factory.CreateClientFor("alice").GetFromJsonAsync<DocumentResponse[]>("/api/documents");

        Assert.That(documents, Has.Length.EqualTo(1));
    }

    [Test]
    public async Task Size_limit_comes_from_configuration()
    {
        await using var factory = new ApiFactory(new() { ["Uploads:MaxDocumentSizeBytes"] = "512" });

        var response = await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents", Valid() with { SizeBytes = 513 });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Disallowed_content_types_are_rejected()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents", Valid() with { ContentType = "application/x-msdownload" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task Share_links_are_unavailable_unless_enabled()
    {
        await using var factory = new ApiFactory();
        var created = await (await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents", Valid())).Content.ReadFromJsonAsync<CreateDocumentResponse>();

        var response = await factory.CreateClientFor("alice").PostAsync(new Uri($"/api/documents/{created!.Document.Id}/share", UriKind.Relative), null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Enabled_share_links_without_a_key_fail_on_use_not_at_startup()
    {
        await using var factory = new ApiFactory(new()
        {
            ["ShareLinks:Enabled"] = "true",
            ["ShareLinks:PublicBaseUrl"] = "https://example.cloudfront.net/",
        });
        var created = await (await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents", Valid())).Content.ReadFromJsonAsync<CreateDocumentResponse>();

        var response = await factory.CreateClientFor("alice").PostAsync(new Uri($"/api/documents/{created!.Document.Id}/share", UriKind.Relative), null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
    }

    [Test]
    public async Task Share_links_resolve_anonymously()
    {
        await using var factory = new ApiFactory(new()
        {
            ["ShareLinks:Enabled"] = "true",
            ["ShareLinks:PublicBaseUrl"] = "https://example.cloudfront.net/",
            ["ShareLinks:SigningKeys:Current"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        });
        var created = await (await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents", Valid())).Content.ReadFromJsonAsync<CreateDocumentResponse>();
        var link = await (await factory.CreateClientFor("alice").PostAsync(new Uri($"/api/documents/{created!.Document.Id}/share", UriKind.Relative), null))
            .Content.ReadFromJsonAsync<ShareLinkResponse>();

        var url = new Uri(link!.Url);
        var shared = await factory.CreateClientFor(subject: null).GetFromJsonAsync<SharedDocumentResponse>(url.PathAndQuery);

        Assert.Multiple(() =>
        {
            Assert.That(url.Host, Is.EqualTo("example.cloudfront.net"));
            Assert.That(shared!.FileName, Is.EqualTo("report.pdf"));
        });
    }

    [Test]
    public async Task Missing_essential_configuration_fails_at_startup()
    {
        await using var factory = new ApiFactory(new() { ["Storage:BucketName"] = "" });

        Assert.That(() => factory.CreateClient(), Throws.InstanceOf<Microsoft.Extensions.Options.OptionsValidationException>());
    }

    [Test]
    public async Task Missing_database_connection_string_fails_at_startup_even_without_schema_creation()
    {
        await using var factory = new ApiFactory(new() { ["ConnectionStrings:Documents"] = null });

        Assert.That(() => factory.CreateClient(), Throws.InvalidOperationException.With.Message.Contains("connection string is not configured"));
    }
}
