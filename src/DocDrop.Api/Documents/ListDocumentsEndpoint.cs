using DocDrop.Api.Http;
using DocDrop.Api.Openapi.Contracts;
using DocDrop.Api.Openapi.Endpoints;
using DocDrop.Documents;

using Microsoft.AspNetCore.Http.HttpResults;

namespace DocDrop.Api.Documents;

public sealed class ListDocumentsEndpoint(RequestContext context, IDocumentStore store) : ListDocumentsEndpointBase
{
    public override async Task<Ok<DocumentResponse[]>> HandleAsync(CancellationToken cancellationToken)
    {
        var documents = await store.ListByOwnerAsync(context.OwnerId, cancellationToken);
        return TypedResults.Ok(documents.Select(d => d.ToResponse()).ToArray());
    }
}
