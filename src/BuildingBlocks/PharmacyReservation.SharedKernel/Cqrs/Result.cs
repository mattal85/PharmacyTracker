using System.Diagnostics.CodeAnalysis;

namespace PharmacyReservation.SharedKernel.Cqrs;

public enum ErrorType
{
    Validation,
    NotFound,
    Conflict,
    Unprocessable,
    Unauthorized,
    Unavailable,
    Failure,
}

/// <summary>Expected business or validation error. Unexpected errors are exceptions.</summary>
public sealed record Error(ErrorType Type, string Code, string Message)
{
    public static Error Validation(string code, string message) => new(ErrorType.Validation, code, message);
    public static Error NotFound(string code, string message) => new(ErrorType.NotFound, code, message);
    public static Error Conflict(string code, string message) => new(ErrorType.Conflict, code, message);
    public static Error Unprocessable(string code, string message) => new(ErrorType.Unprocessable, code, message);
    public static Error Unauthorized(string code, string message) => new(ErrorType.Unauthorized, code, message);
    public static Error Unavailable(string code, string message) => new(ErrorType.Unavailable, code, message);
    public static Error Failure(string code, string message) => new(ErrorType.Failure, code, message);
}

public sealed class Result<T>
{
    private readonly T? _value;

    private Result(T? value, Error? error)
    {
        _value = value;
        Error = error;
    }

    public Error? Error { get; }

    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Error is null;

    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Cannot read the value of a failed result ({Error!.Code}).");

    public static Result<T> Success(T value) => new(value, null);

    public static Result<T> Failure(Error error) => new(default, error);

    public static implicit operator Result<T>(T value) => Success(value);

    public static implicit operator Result<T>(Error error) => Failure(error);
}
