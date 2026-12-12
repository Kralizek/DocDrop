using Amazon.Runtime;

using DocDrop.AppHost.Development;

namespace DocDrop.AppHost.Tests;

public class SharedDevelopmentSettingsTests
{
    private sealed class Journal
    {
        public List<string> Entries { get; } = [];
    }

    private sealed class RecordingSession(Journal journal, AWSCredentials credentials) : IAwsSession
    {
        public Task<AWSCredentials> EnsureAuthenticatedAsync(CancellationToken cancellationToken)
        {
            journal.Entries.Add("sso");
            return Task.FromResult(credentials);
        }
    }

    private sealed class RecordingSource(Journal journal) : ISharedSettingsSource
    {
        public AWSCredentials? UsedCredentials { get; private set; }

        public Task<IReadOnlyDictionary<string, string>> LoadAsync(AWSCredentials credentials, CancellationToken cancellationToken)
        {
            journal.Entries.Add("ssm");
            UsedCredentials = credentials;
            return Task.FromResult<IReadOnlyDictionary<string, string>>(
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Authentication:ClientId"] = "client" });
        }
    }

    [Test]
    public async Task Sso_session_is_validated_before_parameters_are_read()
    {
        var journal = new Journal();
        var credentials = new BasicAWSCredentials("a", "b");
        var source = new RecordingSource(journal);
        var settings = new SharedDevelopmentSettings(new RecordingSession(journal, credentials), source);

        await settings.LoadAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(journal.Entries, Is.EqualTo(new[] { "sso", "ssm" }));
            Assert.That(source.UsedCredentials, Is.SameAs(credentials));
        });
    }

    [Test]
    public void Reading_before_loading_fails_loudly()
    {
        var journal = new Journal();
        var settings = new SharedDevelopmentSettings(new RecordingSession(journal, new AnonymousAWSCredentials()), new RecordingSource(journal));

        Assert.That(() => settings["Authentication:ClientId"], Throws.InvalidOperationException);
    }

    [Test]
    public async Task Missing_keys_point_at_the_outlet()
    {
        var journal = new Journal();
        var settings = new SharedDevelopmentSettings(new RecordingSession(journal, new AnonymousAWSCredentials()), new RecordingSource(journal));
        await settings.LoadAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(settings["authentication:clientid"], Is.EqualTo("client"));
            Assert.That(() => settings["Authentication:Authority"], Throws.InvalidOperationException.With.Message.Contains("outlet"));
        });
    }
}
