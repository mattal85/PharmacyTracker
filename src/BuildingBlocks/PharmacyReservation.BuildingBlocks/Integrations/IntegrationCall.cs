using PharmacyReservation.SharedKernel.Integrations;

namespace PharmacyReservation.BuildingBlocks.Integrations;

public sealed class IntegrationOptions
{
    public const string SectionName = "Integrations";

    /// <summary>Maximum wait for a single external API call (DesignDoc NFR-02).</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);
}

public static class IntegrationCall
{
    /// <summary>Runs an external call with a timeout; timeouts and network errors become <see cref="TransientIntegrationException"/>.</summary>
    public static async Task<T> WithTimeoutAsync<T>(
        Func<CancellationToken, Task<T>> call,
        TimeSpan timeout,
        string operation,
        CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        try
        {
            return await call(timeoutSource.Token);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TransientIntegrationException($"{operation} timed out after {timeout.TotalSeconds:0.#} s.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new TransientIntegrationException($"{operation} failed: {exception.Message}", exception);
        }
    }
}
