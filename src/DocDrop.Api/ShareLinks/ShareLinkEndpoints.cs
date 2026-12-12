using System.Security.Claims;

using DocDrop.Api.Authentication;
using DocDrop.Api.Configuration;
using DocDrop.Documents;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace DocDrop.Api.ShareLinks;

public sealed record ShareLinkResponse(Uri Url, DateTimeOffset ExpiresAt);

public sealed record SharedDocumentResponse(string FileName, string Status);

public static class ShareLinkEndpoints
{
    public static RouteGroupBuilder MapShareLinkEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/documents/{id:guid}/share", CreateAsync).RequireAuthorization(CognitoAuthentication.DocumentOwnerPolicy);
        api.MapGet("/shared/{token}", ResolveAsync).AllowAnonymous();

        return api;
    }

    internal static async Task<Results<Ok<ShareLinkResponse>, NotFound, ProblemHttpResult>> CreateAsync(
        Guid id,
        ClaimsPrincipal user,
        IDocumentStore store,
        IShareLinkSigner signer,
        IOptionsMonitor<ShareLinkOptions> options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        // Optional capability: validated when it is used, not when the process starts.
        var settings = options.CurrentValue;
        if (!settings.Enabled || settings.PublicBaseUrl is null)
        {
            return TypedResults.Problem("Share links are not enabled in this environment.", statusCode: StatusCodes.Status404NotFound);
        }

        var document = await store.FindAsync(id, cancellationToken);
        if (document is null || document.OwnerId != user.GetOwnerId())
        {
            return TypedResults.NotFound();
        }

        try
        {
            var expiresAt = timeProvider.GetUtcNow().Add(settings.LinkLifetime);
            var token = signer.Sign(document.Id, expiresAt);

            return TypedResults.Ok(new ShareLinkResponse(new Uri(settings.PublicBaseUrl, $"api/shared/{token}"), expiresAt));
        }
        catch (ShareLinksUnavailableException ex)
        {
            return TypedResults.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    internal static async Task<Results<Ok<SharedDocumentResponse>, NotFound>> ResolveAsync(
        string token,
        IDocumentStore store,
        IShareLinkSigner signer,
        IOptionsMonitor<ShareLinkOptions> options,
        CancellationToken cancellationToken)
    {
        if (!options.CurrentValue.Enabled || !signer.TryVerify(token, out var documentId))
        {
            return TypedResults.NotFound();
        }

        var document = await store.FindAsync(documentId, cancellationToken);

        return document is null
            ? TypedResults.NotFound()
            : TypedResults.Ok(new SharedDocumentResponse(document.FileName, document.Status.ToString()));
    }
}
