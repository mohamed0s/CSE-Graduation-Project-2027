using Backend.Domain.Identity;

namespace Backend.Application.Auth;

public interface IPasswordHashingService
{
    string HashPassword(User user, string password);
    bool VerifyPassword(User user, string password);
}

public interface ITokenService
{
    (string AccessToken, DateTimeOffset ExpiresAt) GenerateAccessToken(User user, IReadOnlyCollection<string> roles);
    string GenerateRefreshToken();
    string HashRefreshToken(string refreshToken);
    DateTimeOffset GetRefreshTokenExpiry();
    string GeneratePasswordResetToken();
    string HashPasswordResetToken(string resetToken);
    DateTimeOffset GetPasswordResetTokenExpiry();
}

public interface IPhoneNumberNormalizer
{
    bool TryNormalize(string? rawPhoneNumber, out string normalizedE164);
    string NormalizeOrThrow(string rawPhoneNumber);
}

public interface IOtpService
{
    string GenerateOtp();
    string HashOtp(Guid userId, string normalizedPhone, string otp);
    bool VerifyOtp(Guid userId, string normalizedPhone, string otp, string storedHash);
    DateTimeOffset GetOtpExpiry();
    DateTimeOffset GetResendAvailableAt();
    int MaxAttempts { get; }
    int MaxResendsPerHour { get; }
    int ResendCooldownSeconds { get; }
}

public interface ISmsProvider
{
    Task SendOtpAsync(string normalizedPhone, string otpCode, TimeSpan expiresIn, CancellationToken cancellationToken = default);
}

public interface IEmailSender
{
    Task SendPasswordResetAsync(string toEmail, string fullName, string resetToken, TimeSpan expiresIn, CancellationToken cancellationToken = default);
}

public interface IAuthCooldownStore
{
    void EnsureAllowedAndRecord(string scopeKey, DateTimeOffset now, int cooldownSeconds, int maxPerHour);
    void EnsureNotLocked(string scopeKey, DateTimeOffset now);
    void RecordFailure(string scopeKey, DateTimeOffset now, int failureThreshold, int lockoutSeconds);
    void ResetCooldown(string scopeKey);
}

public interface IAuthService
{
    Task<RegisterResponse> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default);
    Task<AuthResponse> VerifyPhoneAsync(VerifyPhoneRequest request, CancellationToken cancellationToken = default);
    Task<ResendOtpResponse> ResendOtpAsync(ResendOtpRequest request, CancellationToken cancellationToken = default);
    Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);
    Task<ForgotPasswordResponse> ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken cancellationToken = default);
    Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default);
    Task<AuthResponse> RefreshAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default);
    Task LogoutAsync(LogoutRequest request, Guid? authenticatedUserId = null, CancellationToken cancellationToken = default);
    Task<CurrentUserProfileDto> GetCurrentUserAsync(Guid userId, CancellationToken cancellationToken = default);
}
