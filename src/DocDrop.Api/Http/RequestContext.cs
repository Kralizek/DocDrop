using System.Diagnostics;

using DocDrop.Api.Authentication;
using HttpValidationProblemDetails = DocDrop.Api.Openapi.Contracts.HttpValidationProblemDetails;
using ProblemDetails = DocDrop.Api.Openapi.Contracts.ProblemDetails;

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

    /// <summary>Problem details with the defaults ASP.NET Core applies (<c>type</c>, <c>title</c>, <c>traceId</c>).</summary>
    public ProblemDetails Problem(int statusCode, string? detail = null)
    {
        var defaults = TypedResults.Problem(detail, statusCode: statusCode).ProblemDetails;

        return new ProblemDetails
        {
            Type = defaults.Type,
            Title = defaults.Title,
            Status = defaults.Status,
            Detail = defaults.Detail,
            TraceId = TraceId,
        };
    }

    /// <summary>A validation problem with the defaults ASP.NET Core applies, keyed by request member.</summary>
    public HttpValidationProblemDetails ValidationProblem(IDictionary<string, string[]> errors)
    {
        var defaults = TypedResults.ValidationProblem(errors).ProblemDetails;

        return new HttpValidationProblemDetails
        {
            Type = defaults.Type,
            Title = defaults.Title,
            Status = defaults.Status,
            Errors = new Dictionary<string, string[]>(defaults.Errors),
            TraceId = TraceId,
        };
    }

    // The same identifier ASP.NET Core's problem details writer adds.
    private string TraceId => Activity.Current?.Id ?? Http.TraceIdentifier;
}
