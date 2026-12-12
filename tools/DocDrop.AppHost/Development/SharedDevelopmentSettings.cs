using Amazon.Runtime;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;

namespace DocDrop.AppHost.Development;

public interface IAwsSession
{
    Task<AWSCredentials> EnsureAuthenticatedAsync(CancellationToken cancellationToken);
}

public interface ISharedSettingsSource
{
    Task<IReadOnlyDictionary<string, string>> LoadAsync(AWSCredentials credentials, CancellationToken cancellationToken);
}

/// <summary>
/// Reads the AppHost outlet (/docdrop/development/apphost/...) published by Terraform. Developers need
/// read access to this path only: no Terraform state, no manual copying.
/// </summary>
public sealed class SsmSharedSettingsSource(string path, Amazon.RegionEndpoint region) : ISharedSettingsSource
{
    public async Task<IReadOnlyDictionary<string, string>> LoadAsync(AWSCredentials credentials, CancellationToken cancellationToken)
    {
        using var ssm = new AmazonSimpleSystemsManagementClient(credentials, region);

        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var request = new GetParametersByPathRequest { Path = path, Recursive = true };

        do
        {
            var response = await ssm.GetParametersByPathAsync(request, cancellationToken);

            foreach (var parameter in response.Parameters ?? [])
            {
                // /docdrop/development/apphost/Authentication/ClientId → Authentication:ClientId
                settings[parameter.Name[path.Length..].Replace('/', ':')] = parameter.Value;
            }

            request.NextToken = response.NextToken;
        }
        while (!string.IsNullOrEmpty(request.NextToken));

        return settings;
    }
}

/// <summary>
/// Holds the shared Development settings. They are loaded once, during <c>BeforeStartEvent</c>, strictly
/// after the SSO session has been validated; resources read them lazily from environment callbacks,
/// which run after <c>BeforeStartEvent</c> completes.
/// </summary>
public sealed class SharedDevelopmentSettings(IAwsSession session, ISharedSettingsSource source)
{
    private IReadOnlyDictionary<string, string>? values;

    public bool IsLoaded => values is not null;

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        // Order matters: the SSM call needs credentials from a valid SSO session.
        var credentials = await session.EnsureAuthenticatedAsync(cancellationToken);
        values = await source.LoadAsync(credentials, cancellationToken);
    }

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        if (values is null)
        {
            throw new InvalidOperationException("Shared Development settings were read before they were loaded.");
        }

        return values.TryGetValue(key, out var value)
            ? value
            : throw new InvalidOperationException($"The shared Development outlet does not publish '{key}'. Has the infrastructure been applied?");
    }
}

/// <summary>
/// Explicit opt-out of AWS for the AppHost (DocDrop:SharedSettings:Offline). Useful for trying the local
/// loop without an AWS account; sign-in will not work unless the values point to a real user pool.
/// </summary>
public sealed class OfflineSharedSettings(IReadOnlyDictionary<string, string> values) : IAwsSession, ISharedSettingsSource
{
    public Task<AWSCredentials> EnsureAuthenticatedAsync(CancellationToken cancellationToken) =>
        Task.FromResult<AWSCredentials>(new AnonymousAWSCredentials());

    public Task<IReadOnlyDictionary<string, string>> LoadAsync(AWSCredentials credentials, CancellationToken cancellationToken) =>
        Task.FromResult(values);
}
