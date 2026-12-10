using System.Buffers.Text;
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace PharmacyReservation.Modules.Orders;

public sealed class TrackingTokenOptions
{
    public const string SectionName = "TrackingTokens";

    [Required, MinLength(32)]
    public string Secret { get; set; } = null!;

    public TimeSpan Lifetime { get; set; } = TimeSpan.FromDays(30);
}

/// <summary>
/// Guest tracking tokens (DesignDoc 9.3). The token is an HMAC of the order id and the client's idempotency key,
/// so a repeated <c>POST /orders</c> returns the same token. Only its SHA-256 hash is stored.
/// </summary>
public sealed class TrackingTokenService(IOptions<TrackingTokenOptions> options)
{
    private readonly byte[] _secret = Encoding.UTF8.GetBytes(options.Value.Secret);

    public TimeSpan Lifetime => options.Value.Lifetime;

    public string Generate(Guid orderId, string idempotencyKey)
    {
        var mac = HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes($"{orderId:N}:{idempotencyKey}"));
        return Base64Url.EncodeToString(mac);
    }

    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static bool Matches(string? token, string expectedHash)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Hash(token)),
            Encoding.ASCII.GetBytes(expectedHash));
    }

    /// <summary>Guest access check shared by every endpoint that takes <c>X-Tracking-Token</c>.</summary>
    public static bool GrantsAccess(string? token, string expectedHash, DateTime expiresAt, DateTime now) =>
        Matches(token, expectedHash) && expiresAt >= now;
}
