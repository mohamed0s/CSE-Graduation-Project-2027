using System.Text.Json;
using Backend.Domain.Exceptions;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Backend.Api.Middleware;

public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalExceptionHandler> _logger;
    private readonly IHostEnvironment _environment;

    public GlobalExceptionHandler(
        ILogger<GlobalExceptionHandler> logger,
        IHostEnvironment environment)
    {
        _logger = logger;
        _environment = environment;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var (statusCode, title, detail, errors, errorCode, retryAfterSeconds) = MapException(exception);

        if (statusCode >= 500)
        {
            _logger.LogError(exception, "Unhandled exception for {Method} {Path}", httpContext.Request.Method, httpContext.Request.Path);
        }
        else
        {
            _logger.LogWarning("Handled {ExceptionType} ({StatusCode}) for {Method} {Path}: {Message}",
                exception.GetType().Name, statusCode, httpContext.Request.Method, httpContext.Request.Path, exception.Message);
        }

        httpContext.Response.StatusCode = statusCode;
        if (retryAfterSeconds.HasValue)
        {
            httpContext.Response.Headers.RetryAfter = retryAfterSeconds.Value.ToString();
            httpContext.Response.Headers["RateLimit-Remaining"] = "0";
            httpContext.Response.Headers["RateLimit-Reset"] = retryAfterSeconds.Value.ToString();
        }

        if (errors is not null)
        {
            var validationProblem = new HttpValidationProblemDetails(errors)
            {
                Status = statusCode,
                Title = title,
                Detail = detail,
                Instance = httpContext.Request.Path,
                Type = $"https://finda.app/errors/{statusCode}"
            };
            validationProblem.Extensions["traceId"] = httpContext.TraceIdentifier;

            await httpContext.Response.WriteAsJsonAsync(
                validationProblem,
                options: null,
                contentType: "application/problem+json",
                cancellationToken);
            return true;
        }

        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = httpContext.Request.Path,
            Type = $"https://finda.app/errors/{statusCode}"
        };
        problem.Extensions["traceId"] = httpContext.TraceIdentifier;
        if (!string.IsNullOrWhiteSpace(errorCode))
        {
            problem.Extensions["errorCode"] = errorCode;
        }
        if (retryAfterSeconds.HasValue)
        {
            problem.Extensions["retryAfterSeconds"] = retryAfterSeconds.Value;
        }

        await httpContext.Response.WriteAsJsonAsync(
            problem,
            options: null,
            contentType: "application/problem+json",
            cancellationToken);
        return true;
    }

    private (int StatusCode, string Title, string Detail, IDictionary<string, string[]>? Errors, string? ErrorCode, int? RetryAfterSeconds) MapException(Exception exception)
    {
        return exception switch
        {
            ValidationException validationEx => (
                StatusCodes.Status400BadRequest,
                "Validation Failed",
                "One or more validation errors occurred.",
                validationEx.Errors
                    .GroupBy(e => JsonNamingPolicy.CamelCase.ConvertName(e.PropertyName))
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray()),
                null,
                null),

            DomainValidationException domainEx => (
                StatusCodes.Status400BadRequest,
                "Bad Request",
                domainEx.Message,
                null,
                domainEx.ErrorCode,
                null),

            UnauthorizedAccessException => (
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                exception.Message,
                null,
                null,
                null),

            ForbiddenException forbiddenEx => (
                StatusCodes.Status403Forbidden,
                "Forbidden",
                forbiddenEx.Message,
                null,
                forbiddenEx.ErrorCode,
                null),

            NotFoundException => (
                StatusCodes.Status404NotFound,
                "Not Found",
                exception.Message,
                null,
                null,
                null),

            ConflictException => (
                StatusCodes.Status409Conflict,
                "Conflict",
                exception.Message,
                null,
                null,
                null),

            RateLimitExceededException rateLimitEx => (
                StatusCodes.Status429TooManyRequests,
                "Too Many Requests",
                rateLimitEx.Message,
                null,
                "RATE_LIMIT_EXCEEDED",
                rateLimitEx.RetryAfterSeconds),

            ExternalServiceException => (
                StatusCodes.Status502BadGateway,
                "Bad Gateway",
                exception.Message,
                null,
                "SMS_DELIVERY_FAILED",
                null),

            _ => (
                StatusCodes.Status500InternalServerError,
                "Internal Server Error",
                _environment.IsDevelopment()
                    ? exception.Message
                    : "An unexpected error occurred.",
                null,
                null,
                null)
        };
    }
}
