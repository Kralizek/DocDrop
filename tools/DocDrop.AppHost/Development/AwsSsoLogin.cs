using System.Diagnostics;

using Amazon.Runtime;
using Amazon.Runtime.CredentialManagement;

using Microsoft.Extensions.Logging;

namespace DocDrop.AppHost.Development;

/// <summary>
/// Ensures the AWS SSO session for a profile is valid, running <c>aws sso login</c> when it has expired.
/// Adapted from https://renatogolia.com/2026/03/15/automating-aws-sso-login-for-aspire-apphost-startup/.
/// </summary>
public sealed class AwsSsoLogin(string profileName, ILogger logger) : IAwsSession
{
    public async Task<AWSCredentials> EnsureAuthenticatedAsync(CancellationToken cancellationToken)
    {
        var credentials = GetSsoCredentials(profileName);

        try
        {
            await credentials.GetCredentialsAsync();
        }
        catch (AmazonClientException ex) when (IsExpiredSso(ex))
        {
            logger.LogWarning("AWS SSO session for profile '{Profile}' is not valid. Starting 'aws sso login'...", profileName);
            await RunLoginAsync(cancellationToken);
            await credentials.GetCredentialsAsync();
        }

        logger.LogInformation("Authenticated to AWS with profile '{Profile}'", profileName);
        return credentials;
    }

    private static SSOAWSCredentials GetSsoCredentials(string profileName)
    {
        var chain = new CredentialProfileStoreChain();

        if (!chain.TryGetAWSCredentials(profileName, out var credentials))
        {
            throw new InvalidOperationException($"AWS profile '{profileName}' not found in shared config. See README: Prerequisites.");
        }

        return credentials as SSOAWSCredentials
               ?? throw new InvalidOperationException($"Profile '{profileName}' is not an AWS SSO (IAM Identity Center) profile.");
    }

    private static bool IsExpiredSso(Exception ex)
    {
        var s = ex.ToString();
        return s.Contains("SSO Token has expired", StringComparison.OrdinalIgnoreCase)
            || s.Contains("can not be refreshed", StringComparison.OrdinalIgnoreCase)
            || s.Contains("The SSO session associated with this profile has expired", StringComparison.OrdinalIgnoreCase)
            || s.Contains("No valid SSO Token could be found.", StringComparison.OrdinalIgnoreCase);
    }

    private async Task RunLoginAsync(CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "aws",
            ArgumentList = { "sso", "login", "--profile", profileName },
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var expectCode = false;

        process.Exited += (_, _) => exit.TrySetResult(process.ExitCode);
        process.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data))
            {
                return;
            }

            var line = e.Data.Trim();
            logger.LogDebug("[aws sso login] {Line}", line);

            if (line.Equals("Then enter the code:", StringComparison.OrdinalIgnoreCase))
            {
                expectCode = true;
            }
            else if (expectCode)
            {
                logger.LogWarning("AWS SSO device code: {Code}", line);
                expectCode = false;
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                logger.LogWarning("[aws sso login][stderr] {Line}", e.Data);
            }
        };

        if (!process.Start())
        {
            throw new InvalidOperationException("Failed to start the AWS CLI. Is AWS CLI v2 installed and on PATH?");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await using var registration = cancellationToken.Register(() =>
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        });

        if (await exit.Task != 0)
        {
            throw new InvalidOperationException($"'aws sso login' failed with exit code {process.ExitCode}.");
        }
    }
}
