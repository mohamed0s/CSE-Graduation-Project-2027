using System.Security.Cryptography;
using System.Text;
using Backend.Application.Auth;
using Backend.Application.Common.Interfaces;
using Backend.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace Backend.Infrastructure.Identity;

public sealed class HmacOtpService : IOtpService
{
    private readonly OtpOptions _options;
    private readonly IDateTimeProvider _clock;
    private readonly byte[] _secretBytes;

    public HmacOtpService(IOptions<OtpOptions> options, IDateTimeProvider clock)
    {
        _options = options.Value;
        _clock = clock;

        if (string.IsNullOrWhiteSpace(_options.Secret) || _options.Secret.Length < 32)
        {
            throw new InvalidOperationException("Otp:Secret must be configured with at least 32 characters.");
        }

        _secretBytes = Encoding.UTF8.GetBytes(_options.Secret);
    }

    public int MaxAttempts => _options.MaxAttempts;
    public int MaxResendsPerHour => _options.MaxResendsPerHour;
    public int ResendCooldownSeconds => _options.ResendCooldownSeconds;

    public string GenerateOtp()
    {
        var maxExclusive = (int)Math.Pow(10, _options.CodeLength);
        var value = RandomNumberGenerator.GetInt32(0, maxExclusive);
        return value.ToString($"D{_options.CodeLength}");
    }

    public string HashOtp(Guid userId, string normalizedPhone, string otp)
    {
        var payload = Encoding.UTF8.GetBytes($"{userId:N}:{normalizedPhone}:{otp}");
        var hash = HMACSHA256.HashData(_secretBytes, payload);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public bool VerifyOtp(Guid userId, string normalizedPhone, string otp, string storedHash)
    {
        if (string.IsNullOrWhiteSpace(storedHash) || storedHash.Length != 64)
        {
            return false;
        }

        byte[] expectedBytes;
        try
        {
            expectedBytes = Convert.FromHexString(storedHash);
        }
        catch (FormatException)
        {
            return false;
        }

        var payload = Encoding.UTF8.GetBytes($"{userId:N}:{normalizedPhone}:{otp}");
        var actualBytes = HMACSHA256.HashData(_secretBytes, payload);
        return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }

    public DateTimeOffset GetOtpExpiry() =>
        _clock.UtcNow.AddMinutes(_options.ExpiryMinutes);

    public DateTimeOffset GetResendAvailableAt() =>
        _clock.UtcNow.AddSeconds(_options.ResendCooldownSeconds);
}
