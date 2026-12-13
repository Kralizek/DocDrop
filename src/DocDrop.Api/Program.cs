using DocDrop.Api.Authentication;
using DocDrop.Api.Configuration;
using DocDrop.Api.Documents;
using DocDrop.Api.Http;
using DocDrop.Api.ShareLinks;
using DocDrop.Documents;

using MinimalOpenAPI;

using Npgsql;

var builder = WebApplication.CreateBuilder(args);

builder.AddApiConfiguration(args);

// Essential configuration: the API cannot serve a single request without it, so it fails at startup.
builder.Services.AddOptions<StorageOptions>().BindConfiguration(StorageOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<UploadPolicyOptions>().BindConfiguration(UploadPolicyOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<CognitoOptions>().BindConfiguration(CognitoOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<DatabaseOptions>().BindConfiguration(DatabaseOptions.SectionName);
builder.Services.AddOptions<CorsOptions>().BindConfiguration(CorsOptions.SectionName);

// Optional capability: bound, but validated by the endpoints that use it.
builder.Services.AddOptions<ShareLinkOptions>().BindConfiguration(ShareLinkOptions.SectionName);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(_ =>
{
    var connectionString = builder.Configuration.GetConnectionString("Documents");
    if (string.IsNullOrWhiteSpace(connectionString))
        throw new InvalidOperationException("The 'Documents' connection string is not configured.");

    return NpgsqlDataSource.Create(connectionString);
});
builder.Services.AddSingleton<PostgresDocumentStore>();
builder.Services.AddSingleton<IDocumentStore>(sp => sp.GetRequiredService<PostgresDocumentStore>());

builder.Services.AddDocumentStorage();
builder.Services.AddSingleton<IShareLinkSigner, ShareLinkSigner>();
builder.Services.AddCognitoAuthentication();
builder.Services.AddProblemDetails();
builder.Services.AddCors();

// The HTTP API: contracts and handler base classes generated from openapi.yaml, implemented under Documents/, ShareLinks/ and Http/.
builder.Services.AddMinimalOpenApi();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<RequestContext>();
builder.Services.OmitUnsetOptionalContractMembers();

var app = builder.Build();

// Validate the connection string even when the API is not responsible for creating the schema.
_ = app.Services.GetRequiredService<NpgsqlDataSource>();

if (app.Configuration.GetValue<bool>("Database:ApplySchemaOnStartup"))
{
    await app.Services.GetRequiredService<PostgresDocumentStore>().EnsureSchemaAsync(CancellationToken.None);
}

app.UseExceptionHandler();
app.UseCors(cors => cors
    .WithOrigins(app.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [])
    .AllowAnyHeader()
    .AllowAnyMethod());
app.UseAuthentication();
app.UseAuthorization();

// CloudFront forwards /api/* to the load balancer, so the contract's paths carry the /api prefix.
// Every operation requires a document owner unless the contract marks it anonymous (see Http/EndpointConfiguration.cs).
app.MapMinimalOpenApiEndpoints().RequireAuthorization(CognitoAuthentication.DocumentOwnerPolicy);

await app.RunAsync();

public partial class Program;
