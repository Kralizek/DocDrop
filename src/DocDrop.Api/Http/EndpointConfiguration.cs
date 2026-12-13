using DocDrop.Api.Openapi.Endpoints;

namespace DocDrop.Api.Http;

// Every generated operation requires a document owner (MapMinimalOpenApiEndpoints in Program.cs), as the
// contract's top-level security requirement says. These are the operations the contract marks `security: []`.

public sealed class GetHealthEndpointConfiguration : GetHealthEndpointConfigurationBase
{
    public override void Configure(RouteHandlerBuilder endpoint) => endpoint.AllowAnonymous();
}

public sealed class GetSharedDocumentEndpointConfiguration : GetSharedDocumentEndpointConfigurationBase
{
    public override void Configure(RouteHandlerBuilder endpoint) => endpoint.AllowAnonymous();
}
