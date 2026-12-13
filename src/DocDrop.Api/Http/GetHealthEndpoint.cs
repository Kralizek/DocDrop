using DocDrop.Api.Openapi.Contracts;
using DocDrop.Api.Openapi.Endpoints;

using Microsoft.AspNetCore.Http.HttpResults;

namespace DocDrop.Api.Http;

public sealed class GetHealthEndpoint : GetHealthEndpointBase
{
    public override Task<Ok<HealthResponse>> HandleAsync(CancellationToken cancellationToken) =>
        Task.FromResult(TypedResults.Ok(new HealthResponse { Status = "ok" }));
}
