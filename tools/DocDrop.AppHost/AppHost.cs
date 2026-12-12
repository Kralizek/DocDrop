using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

using Amazon;

using DocDrop.AppHost.Development;

using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

var options = builder.Configuration.GetSection("DocDrop");
var region = RegionEndpoint.GetBySystemName(options["Aws:Region"]);

// 1. AWS SSO, then the shared Development outlet published by Terraform (/docdrop/development/apphost/...).
var aws = builder.AddAWSSDKConfig()
    .WithProfile(options["Aws:Profile"]!)
    .WithRegion(region);

var shared = builder.AddSharedDevelopmentSettings(aws, options["SharedSettings:Path"]!);

// 2. Local substitutes. Shared state: the Development Cognito user pool (identities).
//    Isolated state: PostgreSQL, the upload bucket and the queue (data). See README: "Shared versus isolated state".
var postgres = builder.AddPostgres("postgres")
    .WithDataVolume("docdrop-postgres")
    .WithLifetime(ContainerLifetime.Persistent);

var database = postgres.AddDatabase("Documents", "docdrop");

var storage = new LocalStorage(
    BucketName: "docdrop-local-uploads",
    QueueName: "docdrop-local-uploaded-documents",
    // Local only. Clients configured through AWS_ENDPOINT_URL_* sign for us-east-1 when no region can be
    // derived from the endpoint, and Floci scopes resources by region; us-east-1 keeps every client aligned.
    Region: "us-east-1",
    Port: options.GetValue("Floci:Port", 4566));

var floci = builder.AddContainer("floci", "floci/floci", "2.6.0")
    .WithHttpEndpoint(port: storage.Port, targetPort: 4566, name: "http")
    .WithEnvironment("FLOCI_BASE_URL", storage.ServiceUrl.ToString().TrimEnd('/'))
    .WithHttpHealthCheck("/_floci/health");

var frontendOrigin = "http://localhost:5280";

builder.Eventing.Subscribe<ResourceReadyEvent>(floci.Resource, (_, cancellationToken) =>
    DevelopmentExtensions.ProvisionLocalStorageAsync(storage.ServiceUrl, storage, frontendOrigin, cancellationToken));

// Anything talking to Floci uses throwaway credentials; real AWS credentials are only needed by the AppHost itself.
void UseLocalAws(EnvironmentCallbackContext context)
{
    context.EnvironmentVariables["AWS_ACCESS_KEY_ID"] = "local";
    context.EnvironmentVariables["AWS_SECRET_ACCESS_KEY"] = "local";
    context.EnvironmentVariables["AWS_REGION"] = storage.Region;
}

// 3. The API: the same configuration contract as on ECS, delivered as environment variables instead of SSM.
var api = builder.AddDotnetProject("api", "../../src/DocDrop.Api/DocDrop.Api.csproj")
    .WithReference(database)
    .WaitFor(database)
    .WaitFor(floci)
    .WithEnvironment(UseLocalAws)
    .WithEnvironment(context =>
    {
        context.EnvironmentVariables["Authentication__Authority"] = shared["Authentication:Authority"];
        context.EnvironmentVariables["Authentication__ClientId"] = shared["Authentication:ClientId"];
        context.EnvironmentVariables["Uploads__MaxDocumentSizeBytes"] = shared["Uploads:MaxDocumentSizeBytes"];
    })
    .WithEnvironment("Storage__BucketName", storage.BucketName)
    .WithEnvironment("Storage__ServiceUrl", storage.ServiceUrl.ToString())
    .WithEnvironment("Storage__ForcePathStyle", "true")
    .WithEnvironment("Database__ApplySchemaOnStartup", "true")
    .WithEnvironment("Cors__AllowedOrigins__0", frontendOrigin)
    .WithEnvironment("ShareLinks__Enabled", "true")
    .WithEnvironment("ShareLinks__SigningKeys__Current", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))
    .WithPersonalOverrides(builder.Configuration);

api.WithEnvironment(context => context.EnvironmentVariables["ShareLinks__PublicBaseUrl"] = api.GetEndpoint("http"));

// 4. The processor runs in the Aspire Lambda emulator, fed by an SQS poller pointed at Floci.
var processor = builder.AddAWSLambdaFunction<Projects.DocDrop_Processor>(
        "processor",
        lambdaHandler: "DocDrop.Processor::DocDrop.Processor.Function::FunctionHandlerAsync")
    .WithReference(database)
    .WaitFor(database)
    .WaitFor(floci)
    .WithEnvironment(UseLocalAws)
    .WithEnvironment(context => context.EnvironmentVariables["Processing__MaxDocumentSizeBytes"] = shared["Uploads:MaxDocumentSizeBytes"])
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

// 5. The frontend: the AppHost materializes the same public contract the deployment pipeline writes.
var frontend = builder.AddDotnetProject("frontend", FrontendProject)
    .WithReference(api)
    .WaitFor(api);

builder.Eventing.Subscribe<BeforeResourceStartedEvent>(frontend.Resource, async (_, cancellationToken) =>
{
    var publicSettings = new JsonObject
    {
        ["Api"] = new JsonObject { ["BaseUrl"] = await api.GetEndpoint("http").GetValueAsync(cancellationToken) + "/" },
        ["Authentication"] = new JsonObject
        {
            ["Authority"] = shared["Authentication:Authority"],
            ["ClientId"] = shared["Authentication:ClientId"],
        },
        ["Uploads"] = new JsonObject { ["MaxDocumentSizeBytes"] = long.Parse(shared["Uploads:MaxDocumentSizeBytes"], System.Globalization.CultureInfo.InvariantCulture) },
    };

    var path = Path.Combine(builder.AppHostDirectory, Path.GetDirectoryName(FrontendProject)!, "wwwroot", "appsettings.json");
    await File.WriteAllTextAsync(path, publicSettings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
});

builder.Build().Run();

internal static partial class Program
{
    private const string FrontendProject = "../../src/DocDrop.Frontend/DocDrop.Frontend.csproj";
}
