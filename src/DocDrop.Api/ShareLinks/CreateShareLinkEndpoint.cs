using DocDrop.Api.Configuration;
using DocDrop.Api.Http;
using DocDrop.Api.Openapi.Contracts;
using DocDrop.Api.Openapi.Endpoints;
using DocDrop.Documents;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace DocDrop.Api.ShareLinks;

public sealed class CreateShareLinkEndpoint(
    RequestContext context,
    IDocumentStore store,
    IShareLinkSigner signer,
    IOptionsMonitor<ShareLinkOptions> options,
    TimeProvider timeProvider) : CreateShareLinkEndpointBase
{
    public override async Task<Results<Ok<ShareLinkResponse>, NotFoundProblem, Status503Problem>> HandleAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        // Optional capability: validated when it is used, not when the process starts.
        var settings = options.CurrentValue;
        if (!settings.Enabled || settings.PublicBaseUrl is null)
        {
            return new NotFoundProblem(context.Problem(StatusCodes.Status404NotFound, "Share links are not enabled in this environment."));
        }

        var document = await store.FindAsync(id, cancellationToken);
        if (document is null || document.OwnerId != context.OwnerId)
        {
            return new NotFoundProblem(context.Problem(StatusCodes.Status404NotFound));
        }

        try
        {
            var expiresAt = timeProvider.GetUtcNow().Add(settings.LinkLifetime);
            var token = signer.Sign(document.Id, expiresAt);

            return TypedResults.Ok(new ShareLinkResponse
            {
                Url = new Uri(settings.PublicBaseUrl, $"api/shared/{token}").OriginalString,
                ExpiresAt = expiresAt,
            });
        }
        catch (ShareLinksUnavailableException ex)
        {
            return new Status503Problem(context.Problem(StatusCodes.Status503ServiceUnavailable, ex.Message));
        }
    }
}
