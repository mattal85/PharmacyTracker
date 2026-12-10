using Microsoft.EntityFrameworkCore;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Orders.Contracts;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Orders.Features.SubmitOrderToPharmacy;
using PharmacyReservation.Modules.Orders.Infrastructure;

namespace PharmacyReservation.Modules.Orders;

internal sealed class OrderPaymentEvents(
    DbContext dbContext,
    TimeProvider timeProvider,
    ILogger<OrderPaymentEvents> logger) : IOrderPaymentEvents
{
    public async Task PaymentSucceededAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var order = await dbContext.Orders().SingleAsync(o => o.Id == orderId, cancellationToken);

        if (order.Status != OrderStatus.PendingPayment)
        {
            // E.g. a late payment for an Expired order: refund flow is outside the sample scope (DesignDoc 13).
            logger.LogWarning(
                "Payment succeeded for order {OrderId} in status {Status}; manual handling required",
                orderId,
                order.Status);
            return;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        order.MarkPaid(now);
        dbContext.OutboxMessages().Add(OutboxMessage.Create(
            order.Id,
            SubmitOrderToPharmacyMessage.EventType,
            new SubmitOrderToPharmacyMessage(order.Id),
            now));
    }
}
