using System.Buffers.Binary;
using System.Security.Cryptography;

using DocDrop.Api.Configuration;

using Microsoft.Extensions.Options;

namespace DocDrop.Api.ShareLinks;

public interface IShareLinkSigner
{
    string Sign(Guid documentId, DateTimeOffset expiresAt);

    bool TryVerify(string token, out Guid documentId);
}

/// <summary>
/// Signs share-link tokens with the current key and accepts the current or previous key, so the
/// independently managed secret can rotate without invalidating links issued just before rotation.
/// <see cref="IOptionsMonitor{TOptions}"/> observes the refreshed secret without restarting the task.
/// </summary>
public sealed class ShareLinkSigner(IOptionsMonitor<ShareLinkOptions> options, TimeProvider timeProvider) : IShareLinkSigner
{
    private const int PayloadLength = 16 + 8;

    public string Sign(Guid documentId, DateTimeOffset expiresAt)
    {
        var key = DecodeKey(options.CurrentValue.SigningKeys.Current)
                  ?? throw new ShareLinksUnavailableException("No current signing key is configured.");

        var payload = new byte[PayloadLength];
        documentId.TryWriteBytes(payload);
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(16), expiresAt.ToUnixTimeSeconds());

        var signature = HMACSHA256.HashData(key, payload);

        return $"{Base64Url(payload)}.{Base64Url(signature)}";
    }

    public bool TryVerify(string token, out Guid documentId)
    {
        documentId = Guid.Empty;

        var parts = token.Split('.');
        if (parts.Length != 2 || !TryDecode(parts[0], out var payload) || !TryDecode(parts[1], out var signature) || payload.Length != PayloadLength)
        {
            return false;
        }

        var keys = new[] { options.CurrentValue.SigningKeys.Current, options.CurrentValue.SigningKeys.Previous };

        var valid = keys
            .Select(DecodeKey)
            .OfType<byte[]>()
            .Any(key => CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, payload), signature));

        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(16)));

        if (!valid || expiresAt <= timeProvider.GetUtcNow())
        {
            return false;
        }

        documentId = new Guid(payload.AsSpan(0, 16));
        return true;
    }

    private static byte[]? DecodeKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var key = Convert.FromBase64String(value);
        return key.Length >= 32 ? key : throw new ShareLinksUnavailableException("Signing keys must be at least 256 bits.");
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static bool TryDecode(string value, out byte[] bytes)
    {
        var base64 = value.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');

        bytes = new byte[base64.Length];
        if (Convert.TryFromBase64String(base64, bytes, out var written))
        {
            bytes = bytes[..written];
            return true;
        }

        bytes = [];
        return false;
    }
}

public sealed class ShareLinksUnavailableException(string message) : Exception(message);
