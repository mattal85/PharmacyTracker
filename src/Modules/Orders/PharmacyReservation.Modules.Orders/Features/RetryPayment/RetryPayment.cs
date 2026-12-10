using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PharmacyReservation.BuildingBlocks.Http;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Orders.Features.GetOrder;
using PharmacyReservation.Modules.Orders.Infrastructure;
using PharmacyReservation.Modules.Payments.Contracts;
using PharmacyReservation.Modules.Reservations.Contracts;
using PharmacyReservation.SharedKernel.Cqrs;

namespace PharmacyReservation.Modules.Orders.Features.RetryPayment;

public sealed record RetryPaymentCommand(Guid OrderId, string? TrackingToken) : ICommand<RetryPaymentResult>;

public sealed record RetryPaymentResult(Guid OrderId, string PaymentUrl);

/// <summary>
/// The customer's next payment attempt after a failed one (DesignDoc 3.5, 4.4). Allowed only while the order
/// is <see cref="OrderStatus.PendingPayment"/>. A pending payment is resumed instead of creating a second one,
/// so repeating the request is safe (filtered unique index on Payment.OrderId).
/// </summary>
internal sealed class RetryPaymentHandler(
    DbContext dbContext,
    IPaymentService payments,
    IReservationService reservations,
    TimeProvider timeProvider) : ICommandHandler<RetryPaymentCommand, RetryPaymentResult>
{
    public async Task<Result<RetryPaymentResult>> HandleAsync(RetryPaymentCommand command, CancellationToken cancellationToken)
    {
        var order = await dbContext.Orders()
            .AsNoTracking()
            .Where(o => o.Id == command.OrderId)
            .Select(o => new { o.Status, o.TotalAmount, o.Currency, o.TrackingTokenHash, o.TrackingTokenExpiresAt })
            .SingleOrDefaultAsync(cancellationToken);

        // Same rule as GET /orders/{id}: missing order and wrong or expired token look the same.
        if (order is null
            || !TrackingTokenService.GrantsAccess(
                command.TrackingToken, order.TrackingTokenHash, order.TrackingTokenExpiresAt, timeProvider.GetUtcNow().UtcDateTime))
        {
            return Error.NotFound("Order.NotFound", "Order not found.");
        }

        if (order.Status != OrderStatus.PendingPayment)
        {
            return Error.Conflict(
                "Order.NotAwaitingPayment",
                $"The order is {order.Status}; a payment can be retried only while it is {OrderStatus.PendingPayment}.");
        }

        if (!await reservations.IsActiveAsync(command.OrderId, timeProvider.GetUtcNow().UtcDateTime, cancellationToken))
        {
            return Error.Conflict("Order.ReservationExpired", "The reservation has expired. Place a new order.");
        }

        var payment = await payments.RetryAsync(command.OrderId, order.TotalAmount, order.Currency, cancellationToken);

        return payment.Outcome switch
        {
            PaymentInitiationOutcome.Started => new RetryPaymentResult(command.OrderId, payment.PaymentUrl!),
            PaymentInitiationOutcome.ProviderUnavailable =>
                Error.Unavailable("Payment.ProviderUnavailable", "The payment provider is temporarily unavailable. Please try again."),
            PaymentInitiationOutcome.AlreadyPaid =>
                Error.Conflict("Order.NotAwaitingPayment", "The order has already been paid."),
            PaymentInitiationOutcome.UnderReview =>
                Error.Conflict("Payment.UnderReview", "An earlier payment is being checked. Do not pay again."),
            _ => throw new UnreachableException($"RetryAsync returned {payment.Outcome}."),
        };
    }
}

internal static class RetryPaymentEndpoint
{
    public static RouteGroupBuilder MapRetryPayment(this RouteGroupBuilder group)
    {
        group.MapPost("/{orderId:guid}/payments", HandleAsync)
            .WithName("RetryPayment")
            .WithSummary("Starts a new payment attempt after a failed one. Requires the tracking token.")
            .Produces<RetryPaymentResult>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return group;
    }

    private static async Task<IResult> HandleAsync(
        Guid orderId,
        [FromHeader(Name = GetOrderEndpoint.TrackingTokenHeader)] string? trackingToken,
        ICommandHandler<RetryPaymentCommand, RetryPaymentResult> handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new RetryPaymentCommand(orderId, trackingToken), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.Error.ToProblem();
    }
}
