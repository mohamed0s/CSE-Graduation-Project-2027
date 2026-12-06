namespace Backend.Application.Auth;

public sealed record RegisterRequest(
    string Email,
    string Password,
    string FullName,
    string PhoneNumber);

public sealed record RegisterResponse(
    Guid UserId,
    string PhoneNumber,
    string Status,
    DateTimeOffset OtpExpiresAt,
    DateTimeOffset ResendAvailableAt);

public sealed record VerifyPhoneRequest(
    string PhoneNumber,
    string Otp);

public sealed record ResendOtpRequest(
    string PhoneNumber);

public sealed record ResendOtpResponse(
    string Message,
    DateTimeOffset ResendAvailableAt);

public sealed record LoginRequest(
    string Identifier,
    string Password);

public sealed record ForgotPasswordRequest(
    string Email);

public sealed record ForgotPasswordResponse(
    string Message);

public sealed record ResetPasswordRequest(
    string Token,
    string NewPassword);

public sealed record RefreshTokenRequest(
    string RefreshToken);

public sealed record LogoutRequest(
    string RefreshToken);

public sealed record AuthUserDto(
    Guid Id,
    string Email,
    string FullName,
    IReadOnlyCollection<string> Roles);

public sealed record AuthResponse(
    string AccessToken,
    DateTimeOffset ExpiresAt,
    string RefreshToken,
    AuthUserDto User);

public sealed record CurrentUserProfileDto(
    Guid Id,
    string Email,
    string FullName,
    string PhoneNumber,
    string Status,
    IReadOnlyCollection<string> Roles,
    Guid? SelectedZoneId,
    string? DefaultAddress,
    DateTimeOffset? PhoneVerifiedAt = null);
