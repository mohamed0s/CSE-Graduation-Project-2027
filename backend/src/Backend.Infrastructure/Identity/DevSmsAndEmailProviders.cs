using System.Collections.Concurrent;
using Backend.Application.Auth;
using Backend.Application.Common.Interfaces;

namespace Backend.Infrastructure.Identity;

public sealed record DevOtpEntry(string PhoneNumber, string Otp, DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt);

public interface IDevOtpStore
{
    void Save(string normalizedPhone, string otp, DateTimeOffset expiresAt);
    bool TryGetLatest(string normalizedPhone, out DevOtpEntry? entry);
}

public sealed class InMemoryDevOtpStore : IDevOtpStore
{
    private readonly ConcurrentDictionary<string, DevOtpEntry> _entries = new(StringComparer.Ordinal);
    private readonly IDateTimeProvider _clock;

    public InMemoryDevOtpStore(IDateTimeProvider clock)
    {
        _clock = clock;
    }

    public void Save(string normalizedPhone, string otp, DateTimeOffset expiresAt)
    {
        _entries[normalizedPhone] = new DevOtpEntry(normalizedPhone, otp, expiresAt, _clock.UtcNow);
    }

    public bool TryGetLatest(string normalizedPhone, out DevOtpEntry? entry) =>
        _entries.TryGetValue(normalizedPhone, out entry);
}

public sealed class DevSmsProvider : ISmsProvider
{
    private readonly IDevOtpStore _store;
    private readonly IDateTimeProvider _clock;

    public DevSmsProvider(IDevOtpStore store, IDateTimeProvider clock)
    {
        _store = store;
        _clock = clock;
    }

    public Task SendOtpAsync(string normalizedPhone, string otpCode, TimeSpan expiresIn, CancellationToken cancellationToken = default)
    {
        _store.Save(normalizedPhone, otpCode, _clock.UtcNow.Add(expiresIn));
        return Task.CompletedTask;
    }
}

public sealed class UnconfiguredSmsProvider : ISmsProvider
{
    public Task SendOtpAsync(string normalizedPhone, string otpCode, TimeSpan expiresIn, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("No production ISmsProvider is configured.");
}

public sealed record DevEmailEntry(string Email, string FullName, string ResetToken, DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt);

public interface IDevEmailStore
{
    void Save(string email, string fullName, string resetToken, DateTimeOffset expiresAt);
    bool TryGetLatest(string email, out DevEmailEntry? entry);
}

public sealed class InMemoryDevEmailStore : IDevEmailStore
{
    private readonly ConcurrentDictionary<string, DevEmailEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly IDateTimeProvider _clock;

    public InMemoryDevEmailStore(IDateTimeProvider clock)
    {
        _clock = clock;
    }

    public void Save(string email, string fullName, string resetToken, DateTimeOffset expiresAt)
    {
        _entries[email] = new DevEmailEntry(email, fullName, resetToken, expiresAt, _clock.UtcNow);
    }

    public bool TryGetLatest(string email, out DevEmailEntry? entry) =>
        _entries.TryGetValue(email, out entry);
}

public sealed class DevEmailSender : IEmailSender
{
    private readonly IDevEmailStore _store;
    private readonly IDateTimeProvider _clock;

    public DevEmailSender(IDevEmailStore store, IDateTimeProvider clock)
    {
        _store = store;
        _clock = clock;
    }

    public Task SendPasswordResetAsync(string toEmail, string fullName, string resetToken, TimeSpan expiresIn, CancellationToken cancellationToken = default)
    {
        _store.Save(toEmail, fullName, resetToken, _clock.UtcNow.Add(expiresIn));
        return Task.CompletedTask;
    }
}

public sealed class UnconfiguredEmailSender : IEmailSender
{
    public Task SendPasswordResetAsync(string toEmail, string fullName, string resetToken, TimeSpan expiresIn, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("No production IEmailSender is configured.");
}
