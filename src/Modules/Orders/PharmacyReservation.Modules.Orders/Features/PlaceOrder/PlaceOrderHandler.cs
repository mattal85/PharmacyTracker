using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PharmacyReservation.BuildingBlocks.Persistence;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Orders.Infrastructure;
using PharmacyReservation.Modules.Payments.Contracts;
using PharmacyReservation.Modules.Pharmacies.Contracts;
using PharmacyReservation.Modules.Reservations.Contracts;
using PharmacyReservation.SharedKernel.Cqrs;
using PharmacyReservation.SharedKernel.Integrations;

namespace PharmacyReservation.Modules.Orders.Features.PlaceOrder;

/// <summary>
/// Places an order: price snapshot → order (Reserving) → atomic reservation → payment (DesignDoc 4.2–4.4).
/// <para>
/// The handler is idempotent and resumable. A retry with the same <c>Idempotency-Key</c> continues
/// from the step where the previous attempt stopped (e.g. after a pharmacy timeout), reusing the
/// idempotency keys saved for the reservation and the payment.
/// </para>
/// <para>
/// There is no ambient transaction: each step is saved before the next external call,
/// so no database transaction is held open while waiting for an external API.
/// </para>
/// </summary>
internal sealed class PlaceOrderHandler(
    DbContext dbContext,
    IPharmacyGateway pharmacies,
    IReservationService reservations,
    IPaymentService payments,
    TrackingTokenService trackingTokens,
    IOptions<DeliveryPricingOptions> deliveryPricing,
    TimeProvider timeProvider) : ICommandHandler<PlaceOrderCommand, PlaceOrderResult>
{
    public async Task<Result<PlaceOrderResult>> HandleAsync(PlaceOrderCommand command, CancellationToken cancellationToken)
    {
        var requestHash = command.ComputeRequestHash();
        var order = await FindByIdempotencyKeyAsync(command.IdempotencyKey, cancellationToken);
        var isNew = false;

        if (order is null)
        {
            var created = await CreateOrderAsync(command, requestHash, cancellationToken);
            if (!created.IsSuccess)
            {
                return created.Error;
            }

            (order, isNew) = created.Value;
        }

        if (order.RequestHash != requestHash)
        {
            return Error.Unprocessable(
                "Order.IdempotencyKeyReused",
                "The Idempotency-Key was already used for a different request. Use a new key for a new order.");
        }

        if (order.Status == OrderStatus.Reserving)
        {
            order = await ReserveAsync(order, cancellationToken);
        }

        string? paymentUrl = null;
        PaymentState? paymentState = null;
        if (order.Status == OrderStatus.PendingPayment)
        {
            // No payment may start for goods that are no longer held (DesignDoc 4.4).
            if (!await reservations.IsActiveAsync(order.Id, Now, cancellationToken))
            {
                paymentState = PaymentState.ReservationExpired;
            }
            else
            {
                // A retry only finishes the interrupted request; a new attempt after a failed payment
                // is a separate, explicit call (POST /orders/{id}/payments).
                var payment = await payments.ResumeAsync(order.Id, order.TotalAmount, order.Currency, cancellationToken);
                paymentUrl = payment.PaymentUrl;
                paymentState = ToState(payment.Outcome);
            }
        }

        return new PlaceOrderResult(
            order.Id,
            order.Status,
            order.TotalAmount,
            order.Currency,
            paymentUrl,
            trackingTokens.Generate(order.Id, order.IdempotencyKey),
            order.CancellationReason,
            isNew,
            paymentState);
    }

    private static PaymentState ToState(PaymentInitiationOutcome outcome) => outcome switch
    {
        PaymentInitiationOutcome.Started => PaymentState.Ready,
        PaymentInitiationOutcome.ProviderUnavailable => PaymentState.ProviderUnavailable,
        PaymentInitiationOutcome.PreviousAttemptFailed => PaymentState.PreviousAttemptFailed,
        PaymentInitiationOutcome.AlreadyPaid => PaymentState.AlreadyPaid,
        PaymentInitiationOutcome.UnderReview => PaymentState.UnderReview,
        _ => throw new UnreachableException($"Unknown payment outcome {outcome}."),
    };

    private async Task<Result<(Order Order, bool IsNew)>> CreateOrderAsync(
        PlaceOrderCommand command,
        string requestHash,
        CancellationToken cancellationToken)
    {
        if (command.Items.GroupBy(i => i.ProductId).Any(g => g.Count() > 1))
        {
            return Error.Validation("Order.DuplicateProduct", "Each product may appear only once in an order.");
        }

        var pharmacy = await pharmacies.FindActiveAsync(command.PharmacyId, cancellationToken);
        if (pharmacy is null)
        {
            return Error.NotFound("Pharmacy.NotFound", $"Pharmacy {command.PharmacyId} does not exist or is inactive.");
        }

        var linesResult = await GetPriceSnapshotAsync(pharmacy.PharmacyId, command.Items, cancellationToken);
        if (!linesResult.IsSuccess)
        {
            return linesResult.Error;
        }

        var now = Now;
        var orderId = Guid.CreateVersion7();
        var trackingToken = trackingTokens.Generate(orderId, command.IdempotencyKey);
        var pricing = deliveryPricing.Value;

        var order = Order.Create(
            orderId,
            pharmacy.PharmacyId,
            customerId: null,
            command.IdempotencyKey,
            requestHash,
            linesResult.Value,
            pricing.Fee,
            pricing.Currency,
            command.PersonalData,
            TrackingTokenService.Hash(trackingToken),
            now + trackingTokens.Lifetime,
            now);

        dbContext.Orders().Add(order);
        reservations.CreatePending(order.Id, order.Items.Select(i => i.Id));

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return (order, true);
        }
        catch (DbUpdateException exception) when (exception.IsUniqueConstraintViolation())
        {
            // A concurrent request with the same Idempotency-Key created the order first.
            dbContext.ChangeTracker.Clear();
            var existing = await FindByIdempotencyKeyAsync(command.IdempotencyKey, cancellationToken)
                ?? throw new InvalidOperationException("Order with a duplicate idempotency key was not found.", exception);
            return (existing, false);
        }
    }

    private async Task<Result<IReadOnlyList<OrderLine>>> GetPriceSnapshotAsync(
        Guid pharmacyId,
        IReadOnlyList<PlaceOrderLine> items,
        CancellationToken cancellationToken)
    {
        var productIds = items.Select(i => i.ProductId).ToList();

        IReadOnlyList<PharmacyProduct> products;
        try
        {
            products = await pharmacies.GetProductsAsync(pharmacyId, productIds, cancellationToken);
        }
        catch (TransientIntegrationException)
        {
            return Error.Unavailable("Pharmacy.Unavailable", "The pharmacy is temporarily unavailable. Please try again.");
        }

        var productsById = products.ToDictionary(p => p.ProductId);
        var unknown = productIds.Where(id => !productsById.ContainsKey(id)).ToList();
        if (unknown.Count > 0)
        {
            return Error.Validation("Order.UnknownProduct", $"Unknown products: {string.Join(", ", unknown)}.");
        }

        if (products.Any(p => p.Currency != deliveryPricing.Value.Currency))
        {
            return Error.Validation("Order.CurrencyMismatch", "All prices must be in the order currency.");
        }

        var invalidPrice = products.FirstOrDefault(p => !Order.IsValidAmount(p.UnitPrice));
        if (invalidPrice is not null)
        {
            // Rounding would change the pharmacy's price, so the order is refused instead.
            return Error.Unprocessable(
                "Order.UnsupportedPrice",
                $"The pharmacy price of {invalidPrice.ProductId} has more than two decimal places.");
        }

        return items
            .Select(i =>
            {
                var product = productsById[i.ProductId];
                return new OrderLine(product.ProductId, product.Name, product.UnitPrice, product.VatRate, i.Quantity);
            })
            .ToList();
    }

    private async Task<Order> ReserveAsync(Order order, CancellationToken cancellationToken)
    {
        var lines = order.Items.Select(i => new ReservationLine(i.ProductId, i.Quantity)).ToList();
        var attempt = await reservations.ReserveAsync(order.Id, order.PharmacyId, lines, cancellationToken);

        switch (attempt.Outcome)
        {
            case ReservationAttemptOutcome.Reserved:
                order.MarkReserved(Now);
                break;
            case ReservationAttemptOutcome.Rejected:
                order.Cancel($"Reservation rejected: {attempt.RejectionReason}", Now);
                break;
            case ReservationAttemptOutcome.Unknown:
                // Order stays Reserving; a retry of the request (or reconciliation, DesignDoc 8.6) resolves it.
                return order;
        }

        try
        {
            // Reservation and order status are saved in one transaction.
            await dbContext.SaveChangesAsync(cancellationToken);
            return order;
        }
        catch (DbUpdateConcurrencyException)
        {
            // A concurrent retry of the same request saved the reservation result first (Order.Version check).
            dbContext.ChangeTracker.Clear();
            return await FindByIdempotencyKeyAsync(order.IdempotencyKey, cancellationToken)
                ?? throw new InvalidOperationException($"Order {order.Id} disappeared during reservation.");
        }
    }

    private Task<Order?> FindByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken) =>
        dbContext.Orders()
            .Include(o => o.Items)
            .SingleOrDefaultAsync(o => o.IdempotencyKey == idempotencyKey, cancellationToken);

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;
}
