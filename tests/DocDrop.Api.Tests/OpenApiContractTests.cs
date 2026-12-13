using DocDrop.Api.Authentication;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Microsoft.OpenApi.YamlReader;

namespace DocDrop.Api.Tests;

/// <summary>
/// The authored document is the contract: it must be valid OpenAPI, and the application must map exactly its
/// operations, with the security its requirements describe. Anything mapped beside it would be an undocumented API.
/// </summary>
public class OpenApiContractTests
{
    private static async Task<OpenApiDocument> LoadAsync()
    {
        var settings = new OpenApiReaderSettings();
        settings.AddYamlReader();

        await using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "openapi.yaml"));
        var result = await OpenApiDocument.LoadAsync(stream, OpenApiConstants.Yaml, settings);

        Assert.That(result.Diagnostic?.Errors, Is.Empty, "The contract is not valid OpenAPI.");
        Assert.That(result.Diagnostic?.SpecificationVersion, Is.EqualTo(OpenApiSpecVersion.OpenApi3_1));
        return result.Document!;
    }

    private static IEnumerable<(string OperationId, string Method, string Path, bool Anonymous)> Operations(OpenApiDocument document) =>
        from path in document.Paths
        from operation in path.Value.Operations!
        let security = operation.Value.Security ?? document.Security
        select (operation.Value.OperationId!, operation.Key.Method.ToUpperInvariant(), path.Key, security is null || security.Count == 0);

    [Test]
    public async Task Contract_is_valid_openapi()
    {
        var document = await LoadAsync();

        Assert.That(document.Paths, Is.Not.Empty);
    }

    [Test]
    public async Task Every_operation_has_a_unique_operation_id()
    {
        var ids = Operations(await LoadAsync()).Select(o => o.OperationId).ToList();

        Assert.That(ids, Is.Unique.And.All.Not.Empty);
    }

    [Test]
    public async Task The_application_maps_exactly_the_contract()
    {
        var expected = Operations(await LoadAsync())
            .Select(o => $"{o.Method} {o.Path} ({o.OperationId})")
            .ToList();

        await using var factory = new ApiFactory();
        var mapped = MappedEndpoints(factory)
            .Select(e => $"{e.Method} {Normalize(e.Endpoint.RoutePattern.RawText!)} ({e.Endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName})")
            .ToList();

        Assert.That(mapped, Is.EquivalentTo(expected));
    }

    [Test]
    public async Task Security_requirements_match_the_authorization_of_each_endpoint()
    {
        var operations = Operations(await LoadAsync()).ToDictionary(o => o.OperationId);

        await using var factory = new ApiFactory();
        foreach (var (endpoint, _) in MappedEndpoints(factory))
        {
            var operation = operations[endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()!.EndpointName];
            var anonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(anonymous, Is.EqualTo(operation.Anonymous), operation.OperationId);
                Assert.That(policies, Is.EqualTo(new[] { CognitoAuthentication.DocumentOwnerPolicy }), operation.OperationId);
            });
        }
    }

    private static IEnumerable<(RouteEndpoint Endpoint, string Method)> MappedEndpoints(ApiFactory factory)
    {
        _ = factory.CreateClient();

        return factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"])
                .Select(method => (endpoint, method)));
    }

    // Route constraints such as {id:guid} come from the parameter schemas; the contract path has none.
    private static string Normalize(string pattern) =>
        System.Text.RegularExpressions.Regex.Replace(pattern, @"\{(\w+):[^}]+\}", "{$1}");
}
