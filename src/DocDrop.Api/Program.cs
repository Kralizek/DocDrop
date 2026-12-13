using DocDrop.Api.Authentication;
using DocDrop.Api.Configuration;
using DocDrop.Api.Documents;
using DocDrop.Api.Http;
using DocDrop.Api.ShareLinks;
using DocDrop.Documents.Persistence;

using Microsoft.EntityFrameworkCore;

using MinimalOpenAPI;

var builder = WebApplication.CreateBuilder(args);

builder.AddApiConfiguration(args);

// Essential configuration: the API cannot serve a single request without it, so it fails at startup.
builder.Services.AddOptions<StorageOptions>().BindConfiguration(StorageOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<UploadPolicyOptions>().BindConfiguration(UploadPolicyOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<CognitoOptions>().BindConfiguration(CognitoOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<CorsOptions>().BindConfiguration(CorsOptions.SectionName);

// Optional capability: bound, but validated by the endpoints that use it.
builder.Services.AddOptions<ShareLinkOptions>().BindConfiguration(ShareLinkOptions.SectionName);

builder.Services.AddSingleton(TimeProvider.System);

// A pooled DbContext and a store per request. The schema belongs to tools/DocDrop.DataMigrator: the API never creates or migrates it.
builder.Services.AddDocumentStore(builder.Configuration);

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

// Essential: validate the connection string at startup. This does not connect to the database.
_ = app.Services.GetRequiredService<DbContextOptions<DocumentsDbContext>>();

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
