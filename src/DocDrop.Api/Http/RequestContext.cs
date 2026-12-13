using DocDrop.Api.Authentication;

using Microsoft.AspNetCore.Mvc;

namespace DocDrop.Api.Http;

/// <summary>
/// What a generated handler needs from the current request beyond its contract inputs: the authenticated
/// owner and the problem details the API writes. Generated handlers receive only the operation's parameters,
/// so the request is reached through <see cref="IHttpContextAccessor"/>.
/// </summary>
public sealed class RequestContext(IHttpContextAccessor accessor)
{
    private HttpContext Http => accessor.HttpContext ?? throw new InvalidOperationException("No HTTP request is in progress.");

    /// <summary>The Cognito subject of the access token. It is never taken from the request body.</summary>
    public string OwnerId => Http.User.GetOwnerId();

    /// <summary>A problem for <paramref name="statusCode"/>. ASP.NET Core's problem details service adds <c>type</c>, <c>title</c> and <c>traceId</c>.</summary>
    public ProblemDetails Problem(int statusCode, string? detail = null) => new() { Status = statusCode, Detail = detail };

    /// <summary>A validation problem keyed by request member, completed by ASP.NET Core's problem details service.</summary>
    public HttpValidationProblemDetails ValidationProblem(IDictionary<string, string[]> errors) => new(errors) { Status = StatusCodes.Status400BadRequest };
}
