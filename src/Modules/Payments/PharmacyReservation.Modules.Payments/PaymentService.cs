using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PharmacyReservation.BuildingBlocks.Integrations;
using PharmacyReservation.BuildingBlocks.Persistence;
using PharmacyReservation.Modules.Payments.Contracts;
using PharmacyReservation.Modules.Payments.Domain;
using PharmacyReservation.Modules.Payments.Infrastructure;
using PharmacyReservation.Modules.Payments.Integration;
using PharmacyReservation.SharedKernel.Integrations;

namespace PharmacyReservation.Modules.Payments;

internal sealed class PaymentService(
    DbContext dbContext,
    IPaymentClient paymentClient,
    IOptions<IntegrationOptions> integrationOptions,
    TimeProvider timeProvider,
    ILogger<PaymentService> logger) : IPaymentService
{
    public Task<PaymentInitiationResult> ResumeAsync(Guid orderId, decimal amount, string currency, CancellationToken cancellationToken) =>
        StartAsync(orderId, amount, currency, newAttemptAllowed: false, cancellationToken);

    public Task<PaymentInitiationResult> RetryAsync(Guid orderId, decimal amount, string currency, CancellationToken cancellationToken) =>
        StartAsync(orderId, amount, currency, newAttemptAllowed: true, cancellationToken);

    private async Task<PaymentInitiationResult> StartAsync(
        Guid orderId,
        decimal amount,
        string currency,
        bool newAttemptAllowed,
        CancellationToken cancellationToken)
    {
        // One query, so the decision is made on a single consistent view: with two queries a concurrent
        // request could insert its payment in between and look like an earlier failed attempt.
        var attempts = await dbContext.Payments()
            .Where(p => p.OrderId == orderId && p.Type == PaymentType.Payment)
            .ToListAsync(cancellationToken);

        if (attempts.Any(p => p.NeedsReview))
        {
            return new PaymentInitiationResult(PaymentInitiationOutcome.UnderReview);
        }

        // The webhook may have confirmed a payment after the caller read the order status.
        if (attempts.Any(p => p.Status == PaymentStatus.Succeeded))
        {
            return new PaymentInitiationResult(PaymentInitiationOutcome.AlreadyPaid);
        }

        var payment = attempts.SingleOrDefault(p => p.Status == PaymentStatus.Pending);
        if (payment is null)
        {
            // A retried POST /orders must not charge the customer again on its own (DesignDoc 4.4).
            if (!newAttemptAllowed && attempts.Count > 0)
            {
                return new PaymentInitiationResult(PaymentInitiationOutcome.PreviousAttemptFailed);
            }

            payment = await CreatePendingAsync(orderId, amount, currency, cancellationToken);
        }

        try
        {
            var request = new CreatePaymentRequest(payment.Id, orderId, payment.Amount, payment.Currency);
            var result = await IntegrationCall.WithTimeoutAsync(
                token => paymentClient.CreatePaymentAsync(request, payment.IdempotencyKey, token),
                integrationOptions.Value.Timeout,
                "PaymentProvider.CreatePayment",
                cancellationToken);

            if (payment.ExternalPaymentId is null)
            {
                payment.AssignExternalId(result.ExternalPaymentId, Now);
                try
                {
                    await dbContext.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    // A concurrent retry or the webhook saved the payment first; both carry the same provider id.
                    dbContext.Entry(payment).State = EntityState.Detached;
                }
            }

            return new PaymentInitiationResult(PaymentInitiationOutcome.Started, result.PaymentUrl);
        }
        catch (TransientIntegrationException exception)
        {
            logger.LogWarning(exception, "Payment initiation for order {OrderId} failed, client may retry", orderId);
            return new PaymentInitiationResult(PaymentInitiationOutcome.ProviderUnavailable);
        }
    }

    private Task<Payment?> FindPendingAsync(Guid orderId, CancellationToken cancellationToken) =>
        dbContext.Payments()
            .Where(p => p.OrderId == orderId && p.Type == PaymentType.Payment && p.Status == PaymentStatus.Pending)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<Payment> CreatePendingAsync(Guid orderId, decimal amount, string currency, CancellationToken cancellationToken)
    {
        // Saved before calling the provider, so a retry after a timeout reuses the same key (DesignDoc 8.1).
        var payment = Payment.Create(orderId, amount, currency, Now);
        dbContext.Payments().Add(payment);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return payment;
        }
        catch (DbUpdateException exception) when (exception.IsUniqueConstraintViolation())
        {
            // A concurrent retry of the same request created the pending payment first.
            dbContext.Entry(payment).State = EntityState.Detached;
            return await FindPendingAsync(orderId, cancellationToken)
                ?? throw new InvalidOperationException($"Pending payment for order {orderId} not found.", exception);
        }
    }

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;
}
