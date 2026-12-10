namespace PharmacyReservation.Modules.Payments.Contracts;

/// <summary>Contract of the Payments module.</summary>
public interface IPaymentService
{
    /// <summary>
    /// Finishes an interrupted <c>POST /orders</c>: resumes the order's pending payment (same idempotency key
    /// at the provider) or creates the first one. Never starts a new attempt after a failed one (DesignDoc 4.4).
    /// </summary>
    Task<PaymentInitiationResult> ResumeAsync(Guid orderId, decimal amount, string currency, CancellationToken cancellationToken);

    /// <summary>
    /// Customer's next payment attempt (<c>POST /orders/{id}/payments</c>): resumes the pending payment
    /// if there is one, otherwise creates a new payment with a new idempotency key.
    /// </summary>
    Task<PaymentInitiationResult> RetryAsync(Guid orderId, decimal amount, string currency, CancellationToken cancellationToken);
}

public enum PaymentInitiationOutcome
{
    /// <summary>The provider accepted the payment; <see cref="PaymentInitiationResult.PaymentUrl"/> is set.</summary>
    Started,

    /// <summary>The provider did not answer in time; the same request can be retried.</summary>
    ProviderUnavailable,

    /// <summary>Only failed or canceled attempts exist; a new one requires <c>POST /orders/{id}/payments</c>.</summary>
    PreviousAttemptFailed,

    /// <summary>A payment of the order has already succeeded; no new one is created.</summary>
    AlreadyPaid,

    /// <summary>An earlier attempt has contradictory provider events; an operator has to resolve it first.</summary>
    UnderReview,
}

public sealed record PaymentInitiationResult(PaymentInitiationOutcome Outcome, string? PaymentUrl = null);
