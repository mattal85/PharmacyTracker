namespace PharmacyReservation.SharedKernel.Cqrs;

/// <summary>An operation that changes system state.</summary>
public interface ICommand<TResult>
{
}

/// <summary>A read-only operation. Query handlers must not change state.</summary>
public interface IQuery<TResult>
{
}

public interface ICommandHandler<in TCommand, TResult>
    where TCommand : ICommand<TResult>
{
    Task<Result<TResult>> HandleAsync(TCommand command, CancellationToken cancellationToken);
}

public interface IQueryHandler<in TQuery, TResult>
    where TQuery : IQuery<TResult>
{
    Task<Result<TResult>> HandleAsync(TQuery query, CancellationToken cancellationToken);
}

/// <summary>Result type for commands that do not return data.</summary>
public readonly record struct Unit
{
    public static readonly Unit Value = default;
}
