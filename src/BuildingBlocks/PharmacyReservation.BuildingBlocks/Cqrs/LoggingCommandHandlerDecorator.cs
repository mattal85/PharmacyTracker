using System.Diagnostics;
using PharmacyReservation.SharedKernel.Cqrs;

namespace PharmacyReservation.BuildingBlocks.Cqrs;

/// <summary>Cross-cutting logging for every command handler, applied by <see cref="CqrsServiceCollectionExtensions"/>.</summary>
internal sealed class LoggingCommandHandlerDecorator<TCommand, TResult>(
    ICommandHandler<TCommand, TResult> inner,
    ILogger<LoggingCommandHandlerDecorator<TCommand, TResult>> logger)
    : ICommandHandler<TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    public async Task<Result<TResult>> HandleAsync(TCommand command, CancellationToken cancellationToken)
    {
        var commandName = typeof(TCommand).Name;
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var result = await inner.HandleAsync(command, cancellationToken);

            if (result.IsSuccess)
            {
                logger.LogInformation("{Command} handled in {ElapsedMs} ms", commandName, stopwatch.ElapsedMilliseconds);
            }
            else
            {
                logger.LogWarning(
                    "{Command} failed with {ErrorCode}: {ErrorMessage}",
                    commandName,
                    result.Error.Code,
                    result.Error.Message);
            }

            return result;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "{Command} threw after {ElapsedMs} ms", commandName, stopwatch.ElapsedMilliseconds);
            throw;
        }
    }
}
