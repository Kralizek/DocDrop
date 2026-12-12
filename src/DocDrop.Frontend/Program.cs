using DocDrop.Frontend;
using DocDrop.Frontend.Configuration;
using DocDrop.Frontend.Services;

using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// wwwroot/appsettings.json is written at deployment (or by the AppHost at F5), never at build time.
builder.Services.Configure<ApiOptions>(builder.Configuration.GetSection(ApiOptions.SectionName));
builder.Services.Configure<UploadOptions>(builder.Configuration.GetSection(UploadOptions.SectionName));

var apiBaseUrl = builder.Configuration.GetValue<Uri>("Api:BaseUrl") ?? new Uri(builder.HostEnvironment.BaseAddress);

builder.Services.AddOidcAuthentication(options =>
{
    // Authority (the Cognito user pool issuer) and ClientId (a public app client using PKCE).
    builder.Configuration.Bind("Authentication", options.ProviderOptions);
    options.ProviderOptions.ResponseType = "code";
    options.ProviderOptions.DefaultScopes.Add("email");
});

// Attaches the access token to API calls only (AuthorizationMessageHandler is registered by AddOidcAuthentication).
builder.Services.AddHttpClient(DocumentsClient.ApiClient, client => client.BaseAddress = apiBaseUrl)
    .AddHttpMessageHandler(sp => sp.GetRequiredService<AuthorizationMessageHandler>()
        .ConfigureHandler(authorizedUrls: [apiBaseUrl.ToString()]));

// Uploads go to S3 with a presigned URL and must not carry the user's token.
builder.Services.AddHttpClient(DocumentsClient.UploadClient);
builder.Services.AddScoped<DocumentsClient>();

await builder.Build().RunAsync();
