namespace Backend.Domain.Exceptions;

public class DomainValidationException : Exception
{
    public string? ErrorCode { get; }

    public DomainValidationException(string message) : base(message) { }

    public DomainValidationException(string message, string? errorCode) : base(message)
    {
        ErrorCode = errorCode;
    }
}

public class NotFoundException : Exception
{
    public NotFoundException(string message) : base(message) { }
}

public class ForbiddenException : Exception
{
    public string? ErrorCode { get; }

    public ForbiddenException(string message) : base(message) { }

    public ForbiddenException(string message, string? errorCode) : base(message)
    {
        ErrorCode = errorCode;
    }
}

public class ConflictException : Exception
{
    public ConflictException(string message) : base(message) { }
}

public class RateLimitExceededException : Exception
{
    public int RetryAfterSeconds { get; }

    public RateLimitExceededException(string message, int retryAfterSeconds) : base(message)
    {
        RetryAfterSeconds = Math.Max(1, retryAfterSeconds);
    }
}

public class ExternalServiceException : Exception
{
    public ExternalServiceException(string message, Exception? innerException = null)
        : base(message, innerException) { }
}
