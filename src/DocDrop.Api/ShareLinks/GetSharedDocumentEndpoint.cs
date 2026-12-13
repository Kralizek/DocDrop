using DocDrop.Api.Configuration;
using DocDrop.Api.Documents;
using DocDrop.Api.Openapi.Contracts;
using DocDrop.Api.Openapi.Endpoints;
using DocDrop.Documents;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace DocDrop.Api.ShareLinks;

public sealed class GetSharedDocumentEndpoint(
    IDocumentStore store,
    IShareLinkSigner signer,
    IOptionsMonitor<ShareLinkOptions> options) : GetSharedDocumentEndpointBase
{
    public override async Task<Results<Ok<SharedDocumentResponse>, NotFound>> HandleAsync(string token, CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled || !signer.TryVerify(token, out var documentId))
        {
            return TypedResults.NotFound();
        }

        var document = await store.FindAsync(documentId, cancellationToken);

        return document is null
            ? TypedResults.NotFound()
            : TypedResults.Ok(new SharedDocumentResponse { FileName = document.FileName, Status = document.Status.ToContract() });
    }
}
