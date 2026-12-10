namespace PharmacyReservation.Modules.Payments.Domain;

public enum PaymentType
{
    Payment,
    Refund,
}

public enum PaymentStatus
{
    Pending,
    Succeeded,
    Failed,
    Canceled,
}

/// <summary>Payment attempt or refund handled by the payment provider (DesignDoc 5.8).</summary>
public sealed class Payment
{
    private Payment()
    {
    }

    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public PaymentType Type { get; private set; }
    public Guid? ParentPaymentId { get; private set; }
    public string? ExternalPaymentId { get; private set; }
    public string IdempotencyKey { get; private set; } = null!;
    public PaymentStatus Status { get; private set; }
    public decimal Amount { get; private set; }
    public string Currency { get; private set; } = null!;
    public string? FailureReason { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    /// <summary>
    /// The provider's events contradict each other, so we do not know whether the money was taken.
    /// While set, the order gets no further payment attempts (DesignDoc 5.8).
    /// </summary>
    public bool NeedsReview { get; private set; }

    public bool IsFinal => Status != PaymentStatus.Pending;

    public void FlagForReview(DateTime now)
    {
        NeedsReview = true;
        UpdatedAt = now;
    }

    public void MarkCanceled(DateTime now)
    {
        EnsurePending();
        Status = PaymentStatus.Canceled;
        UpdatedAt = now;
    }

    public static Payment Create(Guid orderId, decimal amount, string currency, DateTime now)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);
        var id = Guid.CreateVersion7();

        return new Payment
        {
            Id = id,
            OrderId = orderId,
            Type = PaymentType.Payment,
            IdempotencyKey = $"payment-{id:N}",
            Status = PaymentStatus.Pending,
            Amount = amount,
            Currency = currency,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    public void AssignExternalId(string externalPaymentId, DateTime now)
    {
        if (ExternalPaymentId is not null && ExternalPaymentId != externalPaymentId)
        {
            throw new InvalidOperationException($"Payment {Id} already has external id {ExternalPaymentId}.");
        }

        ExternalPaymentId = externalPaymentId;
        UpdatedAt = now;
    }

    public void MarkSucceeded(DateTime now)
    {
        EnsurePending();
        Status = PaymentStatus.Succeeded;
        UpdatedAt = now;
    }

    public void MarkFailed(string? reason, DateTime now)
    {
        EnsurePending();
        Status = PaymentStatus.Failed;
        FailureReason = reason;
        UpdatedAt = now;
    }

    private void EnsurePending()
    {
        if (IsFinal)
        {
            throw new InvalidOperationException($"Payment {Id} is already {Status}.");
        }
    }
}
