using Amazon.CognitoIdentityProvider;
using Amazon.CognitoIdentityProvider.Model;
using Amazon.Runtime;

namespace DocDrop.AppHost.Development;

public sealed record LocalUser(string Email, string Password);

/// <summary>
/// Isolated identity (DocDrop:Identity:Mode = Local): instead of the shared Development user pool,
/// the AppHost creates a user pool, a browser app client and a test user in Floci's Cognito. It
/// plays the same role as the SSM outlet: it produces the settings the local consumers need.
/// No AWS account or SSO session is involved.
/// </summary>
public sealed class LocalIdentity(LocalStorage floci, string frontendOrigin, LocalUser user, long maxDocumentSizeBytes)
    : IAwsSession, ISharedSettingsSource
{
    /// <summary>
    /// Floci's discovery document, re-served from the frontend origin: Floci answers the discovery and
    /// JWKS endpoints without CORS headers (Cognito sends them), so the browser cannot fetch it directly.
    /// </summary>
    public string? DiscoveryDocument { get; private set; }

    public Task<AWSCredentials> EnsureAuthenticatedAsync(CancellationToken cancellationToken) =>
        Task.FromResult<AWSCredentials>(new BasicAWSCredentials("local", "local"));

    public async Task<IReadOnlyDictionary<string, string>> LoadAsync(AWSCredentials credentials, CancellationToken cancellationToken)
    {
        using var cognito = new AmazonCognitoIdentityProviderClient(credentials, new AmazonCognitoIdentityProviderConfig
        {
            ServiceURL = floci.ServiceUrl.ToString(),
            AuthenticationRegion = floci.Region,
        });

        var origin = frontendOrigin.TrimEnd('/');

        // Mirrors infra/environment/identity.tf: email sign-in, public client, authorization code with PKCE.
        var pool = await cognito.CreateUserPoolAsync(new CreateUserPoolRequest
        {
            PoolName = "docdrop-local",
            UsernameAttributes = ["email"],
            AutoVerifiedAttributes = ["email"],
        }, cancellationToken);

        var client = await cognito.CreateUserPoolClientAsync(new CreateUserPoolClientRequest
        {
            UserPoolId = pool.UserPool.Id,
            ClientName = "docdrop-local-browser",
            GenerateSecret = false,
            AllowedOAuthFlowsUserPoolClient = true,
            AllowedOAuthFlows = ["code"],
            AllowedOAuthScopes = ["openid", "email", "profile"],
            SupportedIdentityProviders = ["COGNITO"],
            CallbackURLs = [$"{origin}/authentication/login-callback"],
            LogoutURLs = [$"{origin}/"],
        }, cancellationToken);

        await cognito.AdminCreateUserAsync(new AdminCreateUserRequest
        {
            UserPoolId = pool.UserPool.Id,
            Username = user.Email,
            MessageAction = MessageActionType.SUPPRESS,
            UserAttributes =
            [
                new AttributeType { Name = "email", Value = user.Email },
                new AttributeType { Name = "email_verified", Value = "true" },
            ],
        }, cancellationToken);

        await cognito.AdminSetUserPasswordAsync(new AdminSetUserPasswordRequest
        {
            UserPoolId = pool.UserPool.Id,
            Username = user.Email,
            Password = user.Password,
            Permanent = true,
        }, cancellationToken);

        var authority = $"{floci.ServiceUrl.ToString().TrimEnd('/')}/{pool.UserPool.Id}";

        using var http = new HttpClient();
        DiscoveryDocument = await http.GetStringAsync(new Uri($"{authority}/.well-known/openid-configuration"), cancellationToken);

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Authentication:Authority"] = authority,
            ["Authentication:ClientId"] = client.UserPoolClient.ClientId,
            ["Uploads:MaxDocumentSizeBytes"] = maxDocumentSizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
    }
}
