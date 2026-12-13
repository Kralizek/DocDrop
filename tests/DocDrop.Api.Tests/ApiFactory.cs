using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Encodings.Web;

using DocDrop.Api.Documents;
using DocDrop.Documents;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DocDrop.Api.Tests;

/// <summary>
/// Runs the real API composition with test doubles for the database, S3 and the token issuer.
/// Configuration arrives the way it does locally: plain settings, no AWS calls.
/// </summary>
public sealed class ApiFactory(Dictionary<string, string?>? settings = null) : WebApplicationFactory<Program>
{
    public const string ClientId = "test-client";

    public InMemoryDocumentStore Store { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Storage:BucketName", "test-bucket");
        builder.UseSetting("Authentication:Authority", "https://cognito-idp.eu-north-1.amazonaws.com/eu-north-1_test");
        builder.UseSetting("Authentication:ClientId", ClientId);
        builder.UseSetting("ConnectionStrings:Documents", "Host=unused");

        foreach (var (key, value) in settings ?? [])
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IDocumentStore>(Store);
            services.AddSingleton<IUploadUrlIssuer, FakeUploadUrlIssuer>();

            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.SchemeName, null);
            services.PostConfigure<AuthenticationOptions>(options =>
            {
                options.DefaultScheme = TestAuthenticationHandler.SchemeName;
                options.DefaultAuthenticateScheme = TestAuthenticationHandler.SchemeName;
                options.DefaultChallengeScheme = TestAuthenticationHandler.SchemeName;
            });
        });
    }

    public HttpClient CreateClientFor(string? subject, string clientId = ClientId, string tokenUse = "access")
    {
        var client = CreateClient();

        if (subject is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthenticationHandler.SubjectHeader, subject);
            client.DefaultRequestHeaders.Add(TestAuthenticationHandler.ClientIdHeader, clientId);
            client.DefaultRequestHeaders.Add(TestAuthenticationHandler.TokenUseHeader, tokenUse);
        }

        return client;
    }
}

/// <summary>Builds the claims a Cognito access token would carry, from request headers.</summary>
public sealed class TestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    public const string SubjectHeader = "X-Test-Sub";
    public const string ClientIdHeader = "X-Test-ClientId";
    public const string TokenUseHeader = "X-Test-TokenUse";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(SubjectHeader, out var subject))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity(
        [
            new Claim("sub", subject.ToString()),
            new Claim("client_id", Request.Headers[ClientIdHeader].ToString()),
            new Claim("token_use", Request.Headers[TokenUseHeader].ToString()),
        ], SchemeName);

        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}

public sealed class FakeUploadUrlIssuer : IUploadUrlIssuer
{
    public Task<IssuedUpload> IssueAsync(string objectKey, string contentType, CancellationToken cancellationToken) =>
        Task.FromResult(new IssuedUpload(new Uri($"https://test-bucket.s3.amazonaws.com/{objectKey}?X-Amz-Signature=fake"), DateTimeOffset.UtcNow.AddMinutes(5)));
}

public sealed class InMemoryDocumentStore : IDocumentStore
{
    private readonly ConcurrentDictionary<Guid, Document> documents = new();

    public int Count => documents.Count;

    public Task CreateAsync(Document document, CancellationToken cancellationToken)
    {
        documents[document.Id] = document;
        return Task.CompletedTask;
    }

    public Task<Document?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        Task.FromResult(documents.GetValueOrDefault(id));

    public Task<IReadOnlyList<Document>> ListByOwnerAsync(string ownerId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Document>>(documents.Values.Where(d => d.OwnerId == ownerId).ToList());

    public Task<bool> UpdateStatusAsync(DocumentStatusUpdate update, CancellationToken cancellationToken)
    {
        if (!documents.TryGetValue(update.Id, out var document) || document.OwnerId != update.OwnerId)
        {
            return Task.FromResult(false);
        }

        documents[update.Id] = document with { Status = update.Status };
        return Task.FromResult(true);
    }
}
