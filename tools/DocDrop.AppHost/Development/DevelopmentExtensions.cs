using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SQS;
using Amazon.SQS.Model;

using Aspire.Hosting.AWS;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DocDrop.AppHost.Development;

public static class DevelopmentExtensions
{
    /// <summary>
    /// Validates the AWS SSO session and then loads the shared Development outlet, in that order,
    /// in a single <c>BeforeStartEvent</c> handler so the ordering does not depend on event dispatch.
    /// </summary>
    public static SharedDevelopmentSettings AddSharedDevelopmentSettings(this IDistributedApplicationBuilder builder, IAWSSDKConfig aws, string path)
    {
        var offline = builder.Configuration.GetSection("DocDrop:SharedSettings:Offline");
        if (offline.Exists())
        {
            var values = offline.AsEnumerable(makePathsRelative: true)
                .Where(pair => pair.Value is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Value!, StringComparer.OrdinalIgnoreCase);

            var source = new OfflineSharedSettings(values);
            var offlineSettings = new SharedDevelopmentSettings(source, source);

            builder.Eventing.Subscribe<BeforeStartEvent>(async (@event, cancellationToken) =>
            {
                @event.Services.GetRequiredService<ILogger<SharedDevelopmentSettings>>()
                    .LogWarning("Using offline shared settings: AWS SSO and SSM are skipped.");
                await offlineSettings.LoadAsync(cancellationToken);
            });

            return offlineSettings;
        }

        var profile = aws.Profile ?? throw new InvalidOperationException("An AWS profile is required for the AppHost.");
        var region = aws.Region ?? throw new InvalidOperationException("An AWS region is required for the AppHost.");

        var lazySession = new DeferredAwsSession();
        var settings = new SharedDevelopmentSettings(lazySession, new SsmSharedSettingsSource(path, region));

        builder.Eventing.Subscribe<BeforeStartEvent>(async (@event, cancellationToken) =>
        {
            var logger = @event.Services.GetRequiredService<ILogger<SharedDevelopmentSettings>>();
            lazySession.Inner = new AwsSsoLogin(profile, logger);

            await settings.LoadAsync(cancellationToken);
            logger.LogInformation("Loaded shared Development settings from {Path}", path);
        });

        return settings;
    }

    /// <summary>
    /// Temporary deviations from the shared settings, for features that are not merged yet. They live in
    /// user secrets (PersonalOverrides:{resource}:{ENVIRONMENT_VARIABLE}) and are applied last.
    /// </summary>
    public static IResourceBuilder<T> WithPersonalOverrides<T>(this IResourceBuilder<T> resource, IConfiguration configuration)
        where T : IResourceWithEnvironment
    {
        var overrides = configuration.GetSection($"PersonalOverrides:{resource.Resource.Name}").GetChildren().ToArray();

        return resource.WithEnvironment(context =>
        {
            foreach (var entry in overrides)
            {
                context.Logger.LogWarning("Personal override for {Resource}: {Key}", resource.Resource.Name, entry.Key);
                context.EnvironmentVariables[entry.Key] = entry.Value ?? string.Empty;
            }
        });
    }

    /// <summary>Creates the local bucket, queue, notification and CORS rule in Floci, mirroring Terraform.</summary>
    public static async Task ProvisionLocalStorageAsync(Uri serviceUrl, LocalStorage storage, string frontendOrigin, CancellationToken cancellationToken)
    {
        var credentials = new BasicAWSCredentials("local", "local");

        using var sqs = new AmazonSQSClient(credentials, new AmazonSQSConfig { ServiceURL = serviceUrl.ToString(), AuthenticationRegion = storage.Region });
        using var s3 = new AmazonS3Client(credentials, new AmazonS3Config { ServiceURL = serviceUrl.ToString(), ForcePathStyle = true, AuthenticationRegion = storage.Region });

        var queue = await sqs.CreateQueueAsync(storage.QueueName, cancellationToken);
        var queueArn = (await sqs.GetQueueAttributesAsync(queue.QueueUrl, ["QueueArn"], cancellationToken)).QueueARN;

        if (!(await s3.ListBucketsAsync(cancellationToken)).Buckets?.Any(b => b.BucketName == storage.BucketName) ?? true)
        {
            // us-east-1 takes no location constraint; without UseClientRegion = false the SDK would derive
            // one from the developer's default AWS profile.
            await s3.PutBucketAsync(new PutBucketRequest { BucketName = storage.BucketName, UseClientRegion = false }, cancellationToken);
        }

        await s3.PutCORSConfigurationAsync(new PutCORSConfigurationRequest
        {
            BucketName = storage.BucketName,
            Configuration = new CORSConfiguration
            {
                Rules = [new CORSRule { AllowedOrigins = [frontendOrigin], AllowedMethods = ["PUT"], AllowedHeaders = ["*"], MaxAgeSeconds = 3000 }],
            },
        }, cancellationToken);

        await s3.PutBucketNotificationAsync(new PutBucketNotificationRequest
        {
            BucketName = storage.BucketName,
            QueueConfigurations =
            [
                new QueueConfiguration
                {
                    Queue = queueArn,
                    Events = [EventType.ObjectCreatedAll],
                    Filter = new Filter { S3KeyFilter = new S3KeyFilter { FilterRules = [new FilterRule("prefix", "uploads/")] } },
                },
            ],
        }, cancellationToken);
    }

    private sealed class DeferredAwsSession : IAwsSession
    {
        public IAwsSession? Inner { get; set; }

        public Task<AWSCredentials> EnsureAuthenticatedAsync(CancellationToken cancellationToken) =>
            (Inner ?? throw new InvalidOperationException("The AWS session is not initialized.")).EnsureAuthenticatedAsync(cancellationToken);
    }
}

public sealed record LocalStorage(string BucketName, string QueueName, string Region, int Port)
{
    public Uri ServiceUrl => new($"http://localhost:{Port}");

    /// <summary>Floci accepts both forms; the AWS SDK sends requests to the endpoint override either way.</summary>
    public string QueueUrl => $"{ServiceUrl}000000000000/{QueueName}";
}
