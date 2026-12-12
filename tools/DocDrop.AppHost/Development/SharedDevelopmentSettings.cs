using Amazon;
using Amazon.Extensions.NETCore.Setup;
using Amazon.Runtime;

using Microsoft.Extensions.Configuration;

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
/// Reads the AppHost outlet (/docdrop/development/apphost/...) published by Terraform, with the same
/// official Systems Manager configuration provider the API uses. Developers need read access to this
/// path only: no Terraform state, no manual copying.
/// </summary>
public sealed class SsmSharedSettingsSource(string path, RegionEndpoint region) : ISharedSettingsSource
{
    public Task<IReadOnlyDictionary<string, string>> LoadAsync(AWSCredentials credentials, CancellationToken cancellationToken)
    {
        // The provider loads when the configuration is built, so this runs strictly after the SSO check
        // that produced the credentials.
        var outlet = new ConfigurationBuilder()
            .AddSystemsManager(source =>
            {
                source.Path = path;
                source.Optional = false;
                source.AwsOptions = new AWSOptions { Credentials = credentials, Region = region };
            })
            .Build();

        IReadOnlyDictionary<string, string> settings = outlet.AsEnumerable()
            .Where(pair => pair.Value is not null)
            .ToDictionary(pair => pair.Key, pair => pair.Value!, StringComparer.OrdinalIgnoreCase);

        return Task.FromResult(settings);
    }
}

/// <summary>
/// Holds the shared Development settings. They are loaded once, during <c>BeforeStartEvent</c>, strictly
/// after the SSO session has been validated; resources read them lazily from environment callbacks,
/// which run after <c>BeforeStartEvent</c> completes.
/// </summary>
public sealed class SharedDevelopmentSettings(IAwsSession session, ISharedSettingsSource source)
{
    private readonly TaskCompletionSource loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IReadOnlyDictionary<string, string>? values;

    public bool IsLoaded => values is not null;

    /// <summary>
    /// Completes once the settings are loaded. Resource callbacks await it rather than relying on the
    /// order of AppHost events (a resource's BeforeResourceStartedEvent can fire before its WaitFor
    /// dependencies are ready).
    /// </summary>
    public Task WhenLoaded => loaded.Task;

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Order matters: the SSM call needs credentials from a valid SSO session.
            var credentials = await session.EnsureAuthenticatedAsync(cancellationToken);
            values = await source.LoadAsync(credentials, cancellationToken);
            loaded.TrySetResult();
        }
        catch (Exception ex)
        {
            loaded.TrySetException(ex);
            throw;
        }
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
