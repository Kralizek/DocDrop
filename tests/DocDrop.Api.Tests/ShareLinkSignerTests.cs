using System.Security.Cryptography;

using DocDrop.Api.Configuration;
using DocDrop.Api.ShareLinks;

using Microsoft.Extensions.Options;

namespace DocDrop.Api.Tests;

public class ShareLinkSignerTests
{
    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class MutableOptions(ShareLinkOptions value) : IOptionsMonitor<ShareLinkOptions>
    {
        public ShareLinkOptions CurrentValue { get; set; } = value;

        public ShareLinkOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<ShareLinkOptions, string?> listener) => null;
    }

    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static ShareLinkOptions WithKeys(string? current, string? previous = null) =>
        new() { Enabled = true, SigningKeys = new SigningKeys { Current = current, Previous = previous } };

    private readonly MutableClock clock = new(new DateTimeOffset(2026, 12, 18, 8, 30, 0, TimeSpan.Zero));

    [Test]
    public void Signed_tokens_verify()
    {
        var signer = new ShareLinkSigner(new MutableOptions(WithKeys(NewKey())), clock);
        var id = Guid.NewGuid();

        var token = signer.Sign(id, clock.Now.AddHours(1));

        Assert.That(signer.TryVerify(token, out var verified), Is.True);
        Assert.That(verified, Is.EqualTo(id));
    }

    [Test]
    public void Tokens_signed_before_rotation_verify_with_the_previous_key()
    {
        var oldKey = NewKey();
        var options = new MutableOptions(WithKeys(oldKey));
        var signer = new ShareLinkSigner(options, clock);
        var token = signer.Sign(Guid.NewGuid(), clock.Now.AddHours(1));

        // The secret was rotated and the provider refreshed: the old key moved to Previous.
        options.CurrentValue = WithKeys(NewKey(), oldKey);

        Assert.That(signer.TryVerify(token, out _), Is.True);
    }

    [Test]
    public void Tokens_signed_with_a_retired_key_are_rejected()
    {
        var options = new MutableOptions(WithKeys(NewKey()));
        var signer = new ShareLinkSigner(options, clock);
        var token = signer.Sign(Guid.NewGuid(), clock.Now.AddHours(1));

        options.CurrentValue = WithKeys(NewKey(), NewKey());

        Assert.That(signer.TryVerify(token, out _), Is.False);
    }

    [Test]
    public void Expired_tokens_are_rejected()
    {
        var signer = new ShareLinkSigner(new MutableOptions(WithKeys(NewKey())), clock);
        var token = signer.Sign(Guid.NewGuid(), clock.Now.AddMinutes(5));

        clock.Now = clock.Now.AddMinutes(6);

        Assert.That(signer.TryVerify(token, out _), Is.False);
    }

    [TestCase("")]
    [TestCase("garbage")]
    [TestCase("a.b.c")]
    public void Malformed_tokens_are_rejected(string token)
    {
        var signer = new ShareLinkSigner(new MutableOptions(WithKeys(NewKey())), clock);

        Assert.That(signer.TryVerify(token, out _), Is.False);
    }

    [Test]
    public void Tampered_tokens_are_rejected()
    {
        var signer = new ShareLinkSigner(new MutableOptions(WithKeys(NewKey())), clock);
        var token = signer.Sign(Guid.NewGuid(), clock.Now.AddHours(1));
        var tampered = signer.Sign(Guid.NewGuid(), clock.Now.AddHours(1)).Split('.')[0] + "." + token.Split('.')[1];

        Assert.That(signer.TryVerify(tampered, out _), Is.False);
    }

    [Test]
    public void Signing_without_a_key_reports_the_capability_as_unavailable()
    {
        var signer = new ShareLinkSigner(new MutableOptions(WithKeys(null)), clock);

        Assert.Throws<ShareLinksUnavailableException>(() => signer.Sign(Guid.NewGuid(), clock.Now.AddHours(1)));
    }
}
