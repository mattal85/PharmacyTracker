using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace PharmacyReservation.Modules.Payments.Integration;

public sealed class PaymentsOptions
{
    public const string SectionName = "Payments";

    /// <summary>Shared secret used to verify webhook signatures.</summary>
    [Required, MinLength(32)]
    public string WebhookSecret { get; set; } = null!;
}

/// <summary>Adapter for the payment provider (ADR-003).</summary>
public interface IPaymentClient
{
    /// <summary>Repeated calls with the same idempotency key return the original payment.</summary>
    Task<CreatePaymentResult> CreatePaymentAsync(
        CreatePaymentRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken);
}

public sealed record CreatePaymentRequest(Guid PaymentId, Guid OrderId, decimal Amount, string Currency);

public sealed record CreatePaymentResult(string ExternalPaymentId, string PaymentUrl);

/// <summary>Webhook body sent by the payment provider. <c>MerchantReference</c> is our payment id.</summary>
/// <param name="OccurredAt">When the event happened at the provider; <c>default</c> if the field is missing.</param>
public sealed record PaymentWebhookPayload(
    string EventId,
    string EventType,
    string PaymentId,
    Guid MerchantReference,
    decimal Amount,
    string Currency,
    [property: JsonConverter(typeof(UtcDateTimeOffsetConverter))] DateTimeOffset OccurredAt);

/// <summary>
/// ISO 8601 timestamps. A value without an offset is read as UTC; the default converter would assume the host's
/// local time, so the same webhook would mean different moments on differently configured machines.
/// </summary>
public sealed class UtcDateTimeOffsetConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TryGetDateTimeOffset(out _)
            ? DateTimeOffset.Parse(reader.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)
            : throw new JsonException("Expected an ISO 8601 timestamp.");

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}

public static class PaymentWebhookEventTypes
{
    public const string Succeeded = "payment.succeeded";
    public const string Failed = "payment.failed";
    public const string Canceled = "payment.canceled";
}

/// <summary>HMAC-SHA256 signature of the raw webhook body, sent as <c>X-Signature: sha256=&lt;hex&gt;</c>.</summary>
public static class WebhookSignature
{
    public const string HeaderName = "X-Signature";
    private const string Prefix = "sha256=";

    public static string Compute(string payload, string secret) =>
        Prefix + Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(payload)));

    public static bool IsValid(string payload, string? signature, string secret)
    {
        if (string.IsNullOrEmpty(signature))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Compute(payload, secret)),
            Encoding.ASCII.GetBytes(signature));
    }
}

/// <summary>
/// In-memory payment provider. <see cref="BuildWebhook"/> produces the signed notification
/// the real provider would send after the customer pays.
/// </summary>
public sealed class FakePaymentClient(IOptions<PaymentsOptions> options, TimeProvider timeProvider) : IPaymentClient
{
    private readonly ConcurrentDictionary<string, CreatePaymentResult> _paymentsByKey = new();
    private readonly ConcurrentDictionary<string, CreatePaymentRequest> _requestsByExternalId = new();

    public Task<CreatePaymentResult> CreatePaymentAsync(
        CreatePaymentRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var result = _paymentsByKey.GetOrAdd(idempotencyKey, _ =>
        {
            var externalId = $"PAY-{Guid.NewGuid():N}"[..16].ToUpperInvariant();
            _requestsByExternalId[externalId] = request;
            return new CreatePaymentResult(externalId, $"https://payments.example/pay/{externalId}");
        });

        return Task.FromResult(result);
    }

    public (string Payload, string Signature)? BuildWebhook(string externalPaymentId, bool succeeded)
    {
        if (!_requestsByExternalId.TryGetValue(externalPaymentId, out var request))
        {
            return null;
        }

        var payload = new PaymentWebhookPayload(
            $"EVT-{Guid.NewGuid():N}",
            succeeded ? PaymentWebhookEventTypes.Succeeded : PaymentWebhookEventTypes.Failed,
            externalPaymentId,
            request.PaymentId,
            request.Amount,
            request.Currency,
            timeProvider.GetUtcNow());

        var json = JsonSerializer.Serialize(payload, JsonSerializerOptions.Web);
        return (json, WebhookSignature.Compute(json, options.Value.WebhookSecret));
    }
}
