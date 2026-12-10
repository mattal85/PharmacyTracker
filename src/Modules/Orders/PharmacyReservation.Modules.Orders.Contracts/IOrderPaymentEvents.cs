namespace PharmacyReservation.Modules.Orders.Contracts;

/// <summary>
/// Contract through which the Payments module reports payment results to the Orders module.
/// Changes are only staged; the caller saves them together with the payment update.
/// </summary>
public interface IOrderPaymentEvents
{
    Task PaymentSucceededAsync(Guid orderId, CancellationToken cancellationToken);
}
