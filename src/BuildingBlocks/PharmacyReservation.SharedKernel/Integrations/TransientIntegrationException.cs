namespace PharmacyReservation.SharedKernel.Integrations;

/// <summary>
/// Technical failure of an external call (timeout, network error, unavailable service).
/// The outcome of the operation is unknown: it may have succeeded on the provider side,
/// so it must be retried with the same idempotency key (DesignDoc 8.1).
/// </summary>
public sealed class TransientIntegrationException(string message, Exception? innerException = null)
    : Exception(message, innerException);
