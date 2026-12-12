using System.Security.Claims;

namespace DocDrop.Api.Authentication;

public static class ClaimsPrincipalExtensions
{
    /// <summary>The Cognito subject is the document owner. It is never taken from the request body.</summary>
    public static string GetOwnerId(this ClaimsPrincipal user) =>
        user.FindFirstValue("sub") ?? throw new InvalidOperationException("The access token has no subject.");
}
