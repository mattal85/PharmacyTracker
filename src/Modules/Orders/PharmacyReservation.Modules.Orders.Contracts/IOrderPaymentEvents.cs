namespace PharmacyReservation.Modules.Orders.Contracts;

/// <summary>
/// Contract through which the Payments module reports payment results to the Orders module.
/// Changes are only staged; the caller saves them together with the payment update.
/// </summary>
public interface IOrderPaymentEvents
{
    /// <param name="paidAt">When the customer paid, according to the provider (not when the webhook was processed).</param>
    Task PaymentSucceededAsync(Guid orderId, DateTime paidAt, CancellationToken cancellationToken);
}
