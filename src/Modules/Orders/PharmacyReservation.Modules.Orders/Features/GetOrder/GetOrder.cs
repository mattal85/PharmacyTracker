using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PharmacyReservation.BuildingBlocks.Http;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Orders.Infrastructure;
using PharmacyReservation.SharedKernel.Cqrs;

namespace PharmacyReservation.Modules.Orders.Features.GetOrder;

public sealed record GetOrderQuery(Guid OrderId, string? TrackingToken) : IQuery<OrderDetails>;

public sealed record OrderDetails(
    Guid OrderId,
    OrderStatus Status,
    decimal ItemsAmount,
    decimal DeliveryFee,
    decimal TotalAmount,
    string Currency,
    string? CancellationReason,
    IReadOnlyList<OrderItemDetails> Items,
    IReadOnlyList<OrderStatusChange> StatusHistory,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public sealed record OrderItemDetails(string ProductId, string ProductName, decimal UnitPrice, int Quantity, decimal LineTotal);

public sealed record OrderStatusChange(OrderStatus? From, OrderStatus To, DateTime ChangedAt, string? Reason);

/// <summary>
/// Read side: a no-tracking projection straight into the response DTO, without loading the aggregate
/// or the personal data. Access requires the tracking token, never the order id alone (DesignDoc 9.3).
/// </summary>
internal sealed class GetOrderHandler(DbContext dbContext, TimeProvider timeProvider) : IQueryHandler<GetOrderQuery, OrderDetails>
{
    public async Task<Result<OrderDetails>> HandleAsync(GetOrderQuery query, CancellationToken cancellationToken)
    {
        var row = await dbContext.Orders()
            .AsNoTracking()
            .Where(o => o.Id == query.OrderId)
            .Select(o => new
            {
                o.TrackingTokenHash,
                o.TrackingTokenExpiresAt,
                Details = new OrderDetails(
                    o.Id,
                    o.Status,
                    o.ItemsAmount,
                    o.DeliveryFee,
                    o.TotalAmount,
                    o.Currency,
                    o.CancellationReason,
                    o.Items
                        .Select(i => new OrderItemDetails(i.ProductId, i.ProductName, i.UnitPrice, i.Quantity, i.UnitPrice * i.Quantity))
                        .ToList(),
                    o.StatusHistory
                        .OrderBy(h => h.ChangedAt)
                        .Select(h => new OrderStatusChange(h.PreviousStatus, h.NewStatus, h.ChangedAt, h.Reason))
                        .ToList(),
                    o.CreatedAt,
                    o.UpdatedAt),
            })
            .SingleOrDefaultAsync(cancellationToken);

        // Missing order, wrong token and expired token look the same, so order ids cannot be probed.
        if (row is null
            || !TrackingTokenService.GrantsAccess(
                query.TrackingToken, row.TrackingTokenHash, row.TrackingTokenExpiresAt, timeProvider.GetUtcNow().UtcDateTime))
        {
            return Error.NotFound("Order.NotFound", "Order not found.");
        }

        return row.Details;
    }
}

internal static class GetOrderEndpoint
{
    public const string TrackingTokenHeader = "X-Tracking-Token";

    public static RouteGroupBuilder MapGetOrder(this RouteGroupBuilder group)
    {
        group.MapGet("/{orderId:guid}", HandleAsync)
            .WithName("GetOrder")
            .WithSummary("Returns order status and details. Requires the tracking token.")
            .Produces<OrderDetails>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        return group;
    }

    private static async Task<IResult> HandleAsync(
        Guid orderId,
        [FromHeader(Name = TrackingTokenHeader)] string? trackingToken,
        IQueryHandler<GetOrderQuery, OrderDetails> handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.HandleAsync(new GetOrderQuery(orderId, trackingToken), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.Error.ToProblem();
    }
}
