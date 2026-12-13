using DocDrop.Api.Http;
using DocDrop.Api.Openapi.Contracts;
using DocDrop.Api.Openapi.Endpoints;
using DocDrop.Documents;

using Microsoft.AspNetCore.Http.HttpResults;

namespace DocDrop.Api.Documents;

public sealed class GetDocumentEndpoint(RequestContext context, IDocumentStore store) : GetDocumentEndpointBase
{
    public override async Task<Results<Ok<DocumentResponse>, NotFound>> HandleAsync(Guid id, CancellationToken cancellationToken)
    {
        var document = await store.FindAsync(id, cancellationToken);

        // Someone else's document is indistinguishable from a missing one.
        return document is not null && document.OwnerId == context.OwnerId
            ? TypedResults.Ok(document.ToResponse())
            : TypedResults.NotFound();
    }
}
