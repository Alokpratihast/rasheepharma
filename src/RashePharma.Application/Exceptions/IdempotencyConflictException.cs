namespace RashePharma.Application.Exceptions;

/// <summary>
/// Indicates that an idempotency key was already committed for a different request payload.
/// </summary>
public sealed class IdempotencyConflictException : InvalidOperationException
{
    public IdempotencyConflictException(string message)
        : base(message)
    {
    }
}
