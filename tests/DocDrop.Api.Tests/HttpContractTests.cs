using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace DocDrop.Api.Tests;

/// <summary>
/// Pins the observable HTTP behavior described by <c>src/DocDrop.Api/openapi.yaml</c>: wire names, media types,
/// status codes and empty versus problem bodies. These assertions are independent of how endpoints are mapped.
/// </summary>
public class HttpContractTests
{
    private static readonly object ValidRequest = new { fileName = "report.pdf", contentType = "application/pdf", sizeBytes = 1024 };

    private static Dictionary<string, string?> ShareLinksEnabled(bool withKey = true)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ShareLinks:Enabled"] = "true",
            ["ShareLinks:PublicBaseUrl"] = "https://example.cloudfront.net/",
        };

        if (withKey)
        {
            settings["ShareLinks:SigningKeys:Current"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        }

        return settings;
    }

    private static async Task<JsonObject> CreateDocumentAsync(ApiFactory factory, string subject = "alice")
    {
        var response = await factory.CreateClientFor(subject).PostAsJsonAsync("/api/documents", ValidRequest);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        return (JsonObject)JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    private static async Task AssertEmptyAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(status));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.Empty);
        });
    }

    private static async Task<JsonObject> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.That(response.StatusCode, Is.EqualTo(status));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));

        var problem = (JsonObject)JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.That(problem["status"]!.GetValue<int>(), Is.EqualTo((int)status));
        return problem;
    }

    [Test]
    public async Task Health_returns_status_ok()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClient().GetAsync(new Uri("/api/health", UriKind.Relative));

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("""{"status":"ok"}"""));
        });
    }

    [Test]
    public async Task Create_returns_the_document_upload_url_and_location()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents", ValidRequest);
        var body = (JsonObject)JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var document = (JsonObject)body["document"]!;
        var id = document["id"]!.GetValue<Guid>();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/json"));
            Assert.That(response.Headers.Location?.OriginalString, Is.EqualTo($"/api/documents/{id}"));
            Assert.That(body.Select(p => p.Key), Is.EquivalentTo(new[] { "document", "uploadUrl", "uploadUrlExpiresAt" }));
            Assert.That(document.Select(p => p.Key), Is.EquivalentTo(new[]
            {
                "id", "fileName", "contentType", "status", "sizeBytes", "sha256", "statusReason", "createdAt", "updatedAt",
            }));
            Assert.That(document["fileName"]!.GetValue<string>(), Is.EqualTo("report.pdf"));
            Assert.That(document["status"]!.GetValue<string>(), Is.EqualTo("PendingUpload"));
            Assert.That(document["sizeBytes"], Is.Null, "Unknown until processing; written as null, not omitted.");
            Assert.That(document["sha256"], Is.Null);
            Assert.That(document["statusReason"], Is.Null);
            Assert.That(body["uploadUrl"]!.GetValue<string>(), Does.StartWith($"https://test-bucket.s3.amazonaws.com/uploads/alice/{id}"));
        });
    }

    [Test]
    public async Task Create_keeps_only_the_file_name_of_a_path()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents",
            new { fileName = "../../etc/report.pdf", contentType = "application/pdf", sizeBytes = 1024 });
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

        Assert.That(body["document"]!["fileName"]!.GetValue<string>(), Is.EqualTo("report.pdf"));
    }

    [Test]
    public async Task Create_reports_every_policy_violation_as_a_validation_problem()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents",
            new { fileName = "folder/", contentType = "application/x-msdownload", sizeBytes = 0 });
        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest);
        var errors = (JsonObject)problem["errors"]!;

        Assert.Multiple(() =>
        {
            Assert.That(problem.Select(p => p.Key), Is.EquivalentTo(new[] { "type", "title", "status", "errors", "traceId" }));
            Assert.That(problem["type"]!.GetValue<string>(), Is.EqualTo("https://tools.ietf.org/html/rfc9110#section-15.5.1"));
            Assert.That(problem["title"]!.GetValue<string>(), Is.EqualTo("One or more validation errors occurred."));
            Assert.That(errors.Select(p => p.Key), Is.EquivalentTo(new[] { "FileName", "ContentType", "SizeBytes" }));
            Assert.That(errors["FileName"]![0]!.GetValue<string>(), Is.EqualTo("A file name is required."));
            Assert.That(errors["ContentType"]![0]!.GetValue<string>(), Does.StartWith("Allowed content types: "));
            Assert.That(errors["SizeBytes"]![0]!.GetValue<string>(), Is.EqualTo("Documents must be between 1 and 10485760 bytes."));
        });
    }

    [TestCase("{}")]
    [TestCase("""{"fileName":"report.pdf","contentType":"application/pdf"}""")]
    public async Task Create_rejects_a_body_without_the_required_members_while_binding(string json)
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice").PostAsync(new Uri("/api/documents", UriKind.Relative),
            new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        // The contract lists the members as required: the generated request type rejects their absence
        // like any other malformed body, before the upload policy is evaluated.
        await AssertEmptyAsync(response, HttpStatusCode.BadRequest);
        Assert.That(factory.Store.Count, Is.Zero);
    }

    [Test]
    public async Task Create_reports_null_members_as_a_validation_problem()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice").PostAsync(new Uri("/api/documents", UriKind.Relative),
            new StringContent("""{"fileName":null,"contentType":null,"sizeBytes":0}""", System.Text.Encoding.UTF8, "application/json"));
        var problem = await AssertProblemAsync(response, HttpStatusCode.BadRequest);

        Assert.That(((JsonObject)problem["errors"]!).Select(p => p.Key), Is.EquivalentTo(new[] { "FileName", "ContentType", "SizeBytes" }));
    }

    [Test]
    public async Task Create_rejects_a_malformed_body()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice").PostAsync(new Uri("/api/documents", UriKind.Relative),
            new StringContent("not json", System.Text.Encoding.UTF8, "application/json"));

        await AssertEmptyAsync(response, HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Create_accepts_any_allowed_content_type_regardless_of_case()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice").PostAsJsonAsync("/api/documents",
            new { fileName = "report.pdf", contentType = "APPLICATION/PDF", sizeBytes = 1024 });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
    }

    [Test]
    public async Task Get_returns_the_owners_document()
    {
        await using var factory = new ApiFactory();
        var created = await CreateDocumentAsync(factory);
        var id = created["document"]!["id"]!.GetValue<Guid>();

        var response = await factory.CreateClientFor("alice").GetAsync(new Uri($"/api/documents/{id}", UriKind.Relative));
        var document = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(document["id"]!.GetValue<Guid>(), Is.EqualTo(id));
            Assert.That(JsonNode.DeepEquals(document, created["document"]), Is.True);
        });
    }

    [Test]
    public async Task Get_of_a_missing_document_is_an_empty_404()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice").GetAsync(new Uri($"/api/documents/{Guid.NewGuid()}", UriKind.Relative));

        await AssertEmptyAsync(response, HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Document_ids_must_be_guids()
    {
        await using var factory = new ApiFactory();

        var get = await factory.CreateClientFor("alice").GetAsync(new Uri("/api/documents/not-a-guid", UriKind.Relative));
        var share = await factory.CreateClientFor("alice").PostAsync(new Uri("/api/documents/not-a-guid/share", UriKind.Relative), null);

        await AssertEmptyAsync(get, HttpStatusCode.NotFound);
        await AssertEmptyAsync(share, HttpStatusCode.NotFound);
    }

    [Test]
    public async Task List_returns_a_json_array()
    {
        await using var factory = new ApiFactory();

        var empty = await factory.CreateClientFor("alice").GetAsync(new Uri("/api/documents", UriKind.Relative));
        Assert.That(await empty.Content.ReadAsStringAsync(), Is.EqualTo("[]"));

        var created = await CreateDocumentAsync(factory);
        var listed = JsonNode.Parse(await factory.CreateClientFor("alice").GetStringAsync(new Uri("/api/documents", UriKind.Relative)))!.AsArray();

        Assert.Multiple(() =>
        {
            Assert.That(listed, Has.Count.EqualTo(1));
            Assert.That(JsonNode.DeepEquals(listed[0], created["document"]), Is.True);
        });
    }

    [TestCase("GET", "/api/documents")]
    [TestCase("POST", "/api/documents")]
    [TestCase("GET", "/api/documents/00000000-0000-0000-0000-000000000001")]
    [TestCase("POST", "/api/documents/00000000-0000-0000-0000-000000000001/share")]
    public async Task Owner_operations_challenge_anonymous_callers(string method, string path)
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor(subject: null).SendAsync(new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = method == "POST" ? JsonContent.Create(ValidRequest) : null,
        });

        await AssertEmptyAsync(response, HttpStatusCode.Unauthorized);
    }

    [TestCase("GET", "/api/documents")]
    [TestCase("POST", "/api/documents")]
    [TestCase("GET", "/api/documents/00000000-0000-0000-0000-000000000001")]
    [TestCase("POST", "/api/documents/00000000-0000-0000-0000-000000000001/share")]
    public async Task Owner_operations_forbid_tokens_of_other_clients(string method, string path)
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor("alice", clientId: "some-other-client").SendAsync(new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = method == "POST" ? JsonContent.Create(ValidRequest) : null,
        });

        await AssertEmptyAsync(response, HttpStatusCode.Forbidden);
    }

    [Test]
    public async Task Disabled_share_links_are_a_404_problem()
    {
        await using var factory = new ApiFactory();
        var created = await CreateDocumentAsync(factory);

        var response = await factory.CreateClientFor("alice").PostAsync(new Uri($"/api/documents/{created["document"]!["id"]}/share", UriKind.Relative), null);
        var problem = await AssertProblemAsync(response, HttpStatusCode.NotFound);

        Assert.Multiple(() =>
        {
            Assert.That(problem.Select(p => p.Key), Is.EquivalentTo(new[] { "type", "title", "status", "detail", "traceId" }));
            Assert.That(problem["type"]!.GetValue<string>(), Is.EqualTo("https://tools.ietf.org/html/rfc9110#section-15.5.5"));
            Assert.That(problem["title"]!.GetValue<string>(), Is.EqualTo("Not Found"));
            Assert.That(problem["detail"]!.GetValue<string>(), Is.EqualTo("Share links are not enabled in this environment."));
        });
    }

    [Test]
    public async Task Sharing_someone_elses_document_is_a_404_problem()
    {
        await using var factory = new ApiFactory(ShareLinksEnabled());
        var created = await CreateDocumentAsync(factory, "alice");

        var response = await factory.CreateClientFor("mallory").PostAsync(new Uri($"/api/documents/{created["document"]!["id"]}/share", UriKind.Relative), null);
        var problem = await AssertProblemAsync(response, HttpStatusCode.NotFound);

        // Indistinguishable from a missing document: no detail, and the same shape as the disabled case.
        Assert.That(problem.Select(p => p.Key), Is.EquivalentTo(new[] { "type", "title", "status", "traceId" }));
    }

    [Test]
    public async Task Share_links_without_a_signing_key_are_a_503_problem()
    {
        await using var factory = new ApiFactory(ShareLinksEnabled(withKey: false));
        var created = await CreateDocumentAsync(factory);

        var response = await factory.CreateClientFor("alice").PostAsync(new Uri($"/api/documents/{created["document"]!["id"]}/share", UriKind.Relative), null);

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable);
    }

    [Test]
    public async Task Share_and_resolve_use_the_documented_shapes()
    {
        await using var factory = new ApiFactory(ShareLinksEnabled());
        var created = await CreateDocumentAsync(factory);

        var response = await factory.CreateClientFor("alice").PostAsync(new Uri($"/api/documents/{created["document"]!["id"]}/share", UriKind.Relative), null);
        var link = (JsonObject)JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var url = new Uri(link["url"]!.GetValue<string>());

        var resolved = await factory.CreateClientFor(subject: null).GetAsync(new Uri(url.PathAndQuery, UriKind.Relative));
        var shared = (JsonObject)JsonNode.Parse(await resolved.Content.ReadAsStringAsync())!;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(link.Select(p => p.Key), Is.EquivalentTo(new[] { "url", "expiresAt" }));
            Assert.That(url.AbsolutePath, Does.StartWith("/api/shared/"));
            Assert.That(resolved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(shared.ToJsonString(), Is.EqualTo("""{"fileName":"report.pdf","status":"PendingUpload"}"""));
        });
    }

    [Test]
    public async Task Invalid_share_tokens_are_an_empty_404()
    {
        await using var factory = new ApiFactory(ShareLinksEnabled());

        var response = await factory.CreateClientFor(subject: null).GetAsync(new Uri("/api/shared/not-a-token", UriKind.Relative));

        await AssertEmptyAsync(response, HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Shared_documents_are_hidden_while_share_links_are_disabled()
    {
        await using var factory = new ApiFactory();

        var response = await factory.CreateClientFor(subject: null).GetAsync(new Uri("/api/shared/anything", UriKind.Relative));

        await AssertEmptyAsync(response, HttpStatusCode.NotFound);
    }
}
