using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

using Amazon;

using DocDrop.AppHost.Development;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var builder = DistributedApplication.CreateBuilder(args);

var options = builder.Configuration.GetSection("DocDrop");

var storage = new LocalStorage(
    BucketName: "docdrop-local-uploads",
    QueueName: "docdrop-local-uploaded-documents",
    // Local only. Clients configured through AWS_ENDPOINT_URL_* sign for us-east-1 when no region can be
    // derived from the endpoint, and Floci scopes resources by region; us-east-1 keeps every client aligned.
    Region: "us-east-1",
    Port: options.GetValue("Floci:Port", 4566));

// Fixed, because it is registered as a callback origin in the Development user pool (Terraform:
// local_development_origins) and in the bucket CORS rule. It matches the frontend launch profile.
var frontendOrigin = options["FrontendOrigin"] ?? "http://localhost:5280";

// 1. Identity settings. Shared (default): AWS SSO, then the Development outlet published by Terraform
//    (/docdrop/development/apphost/...). Local: a user pool created in Floci, no AWS account involved.
var isolatedIdentity = string.Equals(options["Identity:Mode"], "Local", StringComparison.OrdinalIgnoreCase);
LocalIdentity? localIdentity = null;
SharedDevelopmentSettings shared;

if (isolatedIdentity)
{
    localIdentity = new LocalIdentity(
        storage,
        frontendOrigin,
        new LocalUser(options["Identity:LocalUser:Email"]!, options["Identity:LocalUser:Password"]!),
        options.GetValue("Identity:MaxDocumentSizeBytes", 10L * 1024 * 1024));

    shared = new SharedDevelopmentSettings(localIdentity, localIdentity);
}
else
{
    var aws = builder.AddAWSSDKConfig()
        .WithProfile(options["Aws:Profile"]!)
        .WithRegion(RegionEndpoint.GetBySystemName(options["Aws:Region"]));

    shared = builder.AddSharedDevelopmentSettings(aws, options["SharedSettings:Path"]!);
}

// 2. Local substitutes. Isolated state: PostgreSQL, the upload bucket and the queue (data).
//    See README: "Shared versus isolated state".
var postgres = builder.AddPostgres("postgres");
if (options.GetValue("Postgres:PersistData", true))
{
    postgres.WithDataVolume("docdrop-postgres").WithLifetime(ContainerLifetime.Persistent);
}

var database = postgres.AddDatabase("Documents", "docdrop");

var floci = builder.AddContainer("floci", "floci/floci", "2.6.0")
    .WithHttpEndpoint(port: storage.Port, targetPort: 4566, name: "http")
    .WithEnvironment("FLOCI_BASE_URL", storage.ServiceUrl.ToString().TrimEnd('/'))
    .WithHttpHealthCheck("/_floci/health");

builder.Eventing.Subscribe<ResourceReadyEvent>(floci.Resource, async (@event, cancellationToken) =>
{
    await DevelopmentExtensions.ProvisionLocalStorageAsync(storage.ServiceUrl, storage, frontendOrigin, cancellationToken);

    if (localIdentity is not null)
    {
        await shared.LoadAsync(cancellationToken);
        @event.Services.GetRequiredService<ILogger<LocalIdentity>>().LogWarning(
            "Local identity: sign in as {Email} (password in DocDrop:Identity:LocalUser:Password). Identities are not shared with any environment.",
            options["Identity:LocalUser:Email"]);
    }
});

// Anything talking to Floci uses throwaway credentials; real AWS credentials are only needed by the AppHost itself.
void UseLocalAws(EnvironmentCallbackContext context)
{
    context.EnvironmentVariables["AWS_ACCESS_KEY_ID"] = "local";
    context.EnvironmentVariables["AWS_SECRET_ACCESS_KEY"] = "local";
    context.EnvironmentVariables["AWS_REGION"] = storage.Region;
}

// 3. The data migrator: applies pending migrations once and exits, as the one-off ECS task does on deployment.
//    Same contract as in the cloud: ConnectionStrings__Documents, here from the database reference.
var migrator = builder.AddDotnetProject("migrator", "../../tools/DocDrop.DataMigrator/DocDrop.DataMigrator.csproj")
    .WithReference(database)
    .WaitFor(database);

// 4. The API: the same configuration contract as on ECS, delivered as environment variables instead of SSM.
//    It starts only after a successful migration; a failed one leaves it waiting, as a failed deployment would.
var api = builder.AddDotnetProject("api", "../../src/DocDrop.Api/DocDrop.Api.csproj")
    .WithHttpHealthCheck("/api/health")
    .WithReference(database)
    .WaitForCompletion(migrator)
    .WaitFor(floci)
    .WithEnvironment(UseLocalAws)
    .WithEnvironment(async context =>
    {
        await shared.WhenLoaded.WaitAsync(context.CancellationToken);
        var authority = shared["Authentication:Authority"];
        context.EnvironmentVariables["Authentication__Authority"] = authority;
        context.EnvironmentVariables["Authentication__ClientId"] = shared["Authentication:ClientId"];
        context.EnvironmentVariables["Uploads__MaxDocumentSizeBytes"] = shared["Uploads:MaxDocumentSizeBytes"];

        // An explicit setting, not an environment check: only a local issuer is served over plain HTTP.
        context.EnvironmentVariables["Authentication__RequireHttpsMetadata"] = authority.StartsWith("https://", StringComparison.Ordinal) ? "true" : "false";
    })
    .WithEnvironment("Storage__BucketName", storage.BucketName)
    .WithEnvironment("Storage__ServiceUrl", storage.ServiceUrl.ToString())
    .WithEnvironment("Storage__ForcePathStyle", "true")
    .WithEnvironment("ShareLinks__Enabled", "true")
    .WithEnvironment("ShareLinks__SigningKeys__Current", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

api.WithEnvironment(context =>
{
    context.EnvironmentVariables["ShareLinks__PublicBaseUrl"] = api.GetEndpoint("http");
    context.EnvironmentVariables["Cors__AllowedOrigins__0"] = frontendOrigin;
}).WithPersonalOverrides(builder.Configuration);

// 5. The processor runs in the Aspire Lambda emulator, fed by an SQS poller pointed at Floci.
var processor = builder.AddAWSLambdaFunction<Projects.DocDrop_Processor>(
        "processor",
        lambdaHandler: "DocDrop.Processor::DocDrop.Processor.Function::FunctionHandlerAsync")
    .WithReference(database)
    .WaitForCompletion(migrator)
    .WaitFor(floci)
    .WithEnvironment(UseLocalAws)
    .WithEnvironment(async context =>
    {
        await shared.WhenLoaded.WaitAsync(context.CancellationToken);
        context.EnvironmentVariables["Processing__MaxDocumentSizeBytes"] = shared["Uploads:MaxDocumentSizeBytes"];
    })
    .WithEnvironment("Storage__BucketName", storage.BucketName)
    .WithEnvironment("Storage__ServiceUrl", storage.ServiceUrl.ToString())
    .WithEnvironment("Storage__ForcePathStyle", "true")
    .WithEnvironment("Scanner__Enabled", "true")
    .WithEnvironment("Scanner__ApiKey", "local-simulated-scanner-key")
    .WithSQSEventSource(storage.QueueUrl)
    .WithPersonalOverrides(builder.Configuration);

// The poller is a separate process; point its SQS client at Floci too.
var poller = builder.Resources.OfType<ExecutableResource>().Single(r => r.Name == $"SQSEventSource-{processor.Resource.Name}");
builder.CreateResourceBuilder(poller)
    .WithEnvironment(UseLocalAws)
    .WithEnvironment("AWS_ENDPOINT_URL_SQS", storage.ServiceUrl.ToString())
    .WaitFor(floci);

// 6. The frontend: the AppHost materializes the same public contract the deployment pipeline writes.
var frontend = builder.AddDotnetProject("frontend", FrontendProject)
    .WithHttpHealthCheck("/appsettings.json")
    .WithReference(api)
    .WaitFor(api);

builder.Eventing.Subscribe<BeforeResourceStartedEvent>(frontend.Resource, async (_, cancellationToken) =>
{
    await shared.WhenLoaded.WaitAsync(cancellationToken);
    var wwwroot = Path.Combine(builder.AppHostDirectory, Path.GetDirectoryName(FrontendProject)!, "wwwroot");

    var authentication = new JsonObject
    {
        ["Authority"] = shared["Authentication:Authority"],
        ["ClientId"] = shared["Authentication:ClientId"],
    };

    if (localIdentity?.DiscoveryDocument is { } discovery)
    {
        // Local identity only: see LocalIdentity.DiscoveryDocument.
        await File.WriteAllTextAsync(Path.Combine(wwwroot, "local-oidc-configuration.json"), discovery, cancellationToken);
        authentication["MetadataUrl"] = $"{frontendOrigin}/local-oidc-configuration.json";
    }

    var publicSettings = new JsonObject
    {
        ["Api"] = new JsonObject { ["BaseUrl"] = await api.GetEndpoint("http").GetValueAsync(cancellationToken) + "/" },
        ["Authentication"] = authentication,
        ["Uploads"] = new JsonObject { ["MaxDocumentSizeBytes"] = long.Parse(shared["Uploads:MaxDocumentSizeBytes"], System.Globalization.CultureInfo.InvariantCulture) },
    };

    await File.WriteAllTextAsync(Path.Combine(wwwroot, "appsettings.json"), publicSettings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
});

builder.Build().Run();

internal static partial class Program
{
    private const string FrontendProject = "../../src/DocDrop.Frontend/DocDrop.Frontend.csproj";
}
