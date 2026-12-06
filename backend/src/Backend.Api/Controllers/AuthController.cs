using Backend.Application.Auth;
using Backend.Application.Common.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Backend.Api.Controllers;

/// <summary>
/// FINDA Authentication &amp; Session Management endpoints (`/api/v1/auth`).
/// </summary>
[ApiController]
[Route("api/v1/auth")]
[Produces("application/json", "application/problem+json")]
public sealed class AuthController : ControllerBase
{
    private readonly IAuthService _authService;
    private readonly ICurrentUserService _currentUser;

    public AuthController(IAuthService authService, ICurrentUserService currentUser)
    {
        _authService = authService;
        _currentUser = currentUser;
    }

    /// <summary>
    /// Register a new customer account and send a 6-digit phone verification OTP.
    /// </summary>
    /// <remarks>
    /// Creates an account in `PENDING_VERIFICATION` status with the `CUSTOMER` role.
    /// Does **not** issue JWT access or refresh tokens until `/api/v1/auth/verify-phone` succeeds.
    /// Egyptian local mobile numbers (e.g. `01010122847`) and valid international E.164 numbers are normalized to E.164 (`+201010122847`).
    /// Re-submitting the exact same normalized email and phone for an existing `PENDING_VERIFICATION` account reuses the pending user and issues a new OTP when the 60-second cooldown permits.
    /// Rate limited by IP (`AuthOtpPolicy`) and per-phone cooldown (60s, max 5/hour).
    /// </remarks>
    /// <response code="202">Account created or pending registration retried; 6-digit OTP dispatched to normalized phone.</response>
    /// <response code="400">Validation failed (ProblemDetails with camelCase `errors`).</response>
    /// <response code="409">Email or phone belongs to an existing conflicting account.</response>
    /// <response code="429">Resend cooldown (60s), hourly cap (5/hour), or IP rate limit exceeded.</response>
    /// <response code="502">SMS provider failed to dispatch OTP (cooldown cleared for immediate retry).</response>
    [AllowAnonymous]
    [EnableRateLimiting("RegisterPolicy")]
    [HttpPost("register")]
    [ProducesResponseType(typeof(RegisterResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(HttpValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<RegisterResponse>> Register(
        [FromBody] RegisterRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _authService.RegisterAsync(request, cancellationToken);
        return Accepted(result);
    }

    /// <summary>
    /// Verify the 6-digit phone OTP to activate the account and issue JWT + refresh tokens.
    /// </summary>
    /// <remarks>
    /// Validates the 6-digit OTP against its HMAC-SHA256 hash using constant-time comparison.
    /// Enforces 5-minute expiration, maximum 5 failed attempts per OTP, and single-use consumption.
    /// Returns generic `401` when no active OTP exists (including unknown or already-verified phones) to prevent account enumeration.
    /// </remarks>
    /// <response code="200">Phone verified, account activated (`ACTIVE`), and tokens issued.</response>
    /// <response code="400">Invalid request format, expired OTP (`OTP_EXPIRED`), or max attempts exceeded (`OTP_MAX_ATTEMPTS`).</response>
    /// <response code="401">Invalid verification code or no active OTP.</response>
    /// <response code="403">Account is suspended or deleted (`ACCOUNT_INACTIVE`).</response>
    /// <response code="429">IP verification rate limit exceeded.</response>
    [AllowAnonymous]
    [EnableRateLimiting("VerifyPhonePolicy")]
    [HttpPost("verify-phone")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthResponse>> VerifyPhone(
        [FromBody] VerifyPhoneRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _authService.VerifyPhoneAsync(request, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Request a new 6-digit phone verification OTP for an unverified account.
    /// </summary>
    /// <remarks>
    /// Enumeration-safe: returns the same `200 OK` message and enforces the same 60-second cooldown and 5/hour cap regardless of whether the phone number is unknown, active, or pending.
    /// Actually dispatches an SMS only if the normalized phone belongs to a `PENDING_VERIFICATION` account.
    /// </remarks>
    /// <response code="200">Generic confirmation message with `resendAvailableAt` timestamp.</response>
    /// <response code="400">Invalid phone number format.</response>
    /// <response code="429">60-second cooldown, 5/hour cap, or IP rate limit exceeded.</response>
    /// <response code="502">SMS provider failed to dispatch OTP (cooldown cleared for immediate retry).</response>
    [AllowAnonymous]
    [EnableRateLimiting("ResendOtpPolicy")]
    [HttpPost("resend-otp")]
    [ProducesResponseType(typeof(ResendOtpResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(HttpValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<ResendOtpResponse>> ResendOtp(
        [FromBody] ResendOtpRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _authService.ResendOtpAsync(request, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Authenticate with either email or phone number (`identifier`) and password.
    /// </summary>
    /// <remarks>
    /// Detects whether `identifier` is an email (contains `@`) or phone number, normalizes it, and verifies credentials.
    /// Login succeeds **only** if `status == ACTIVE` and `phoneVerifiedAt != null`.
    /// Pending accounts receive `403 Forbidden` with `errorCode: "PHONE_NOT_VERIFIED"`.
    /// </remarks>
    /// <response code="200">Authentication succeeded; returns JWT access token (15m) and refresh token (14d).</response>
    /// <response code="400">Invalid identifier or missing password.</response>
    /// <response code="401">Invalid credentials.</response>
    /// <response code="403">Phone not verified (`PHONE_NOT_VERIFIED`) or account inactive/suspended (`ACCOUNT_INACTIVE`).</response>
    /// <response code="429">IP login rate limit exceeded.</response>
    [AllowAnonymous]
    [EnableRateLimiting("LoginPolicy")]
    [HttpPost("login")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(HttpValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthResponse>> Login(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _authService.LoginAsync(request, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Request an email password-reset token (email-only recovery).
    /// </summary>
    /// <remarks>
    /// Always returns a generic `200 OK` response (even for unknown emails, pending accounts, or email delivery failures) to prevent account enumeration.
    /// Enforces a 60-second per-email cooldown and 5/hour cap. Reset tokens expire after 30 minutes and are single-use.
    /// </remarks>
    /// <response code="200">Generic confirmation message.</response>
    /// <response code="400">Invalid email format.</response>
    /// <response code="429">Per-email cooldown (60s), hourly cap (5/hour), or IP rate limit exceeded.</response>
    [AllowAnonymous]
    [EnableRateLimiting("ForgotPasswordPolicy")]
    [HttpPost("forgot-password")]
    [ProducesResponseType(typeof(ForgotPasswordResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(HttpValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<ForgotPasswordResponse>> ForgotPassword(
        [FromBody] ForgotPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _authService.ForgotPasswordAsync(request, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Reset the user's password using a valid single-use email reset token.
    /// </summary>
    /// <remarks>
    /// Atomically consumes the SHA-256 hashed reset token, updates the PBKDF2 password hash, and revokes **all** active refresh tokens across all sessions.
    /// Only `ACTIVE`, phone-verified accounts can complete password reset.
    /// </remarks>
    /// <response code="204">Password updated and all active refresh tokens revoked.</response>
    /// <response code="400">Invalid, expired, or already-used reset token (`INVALID_RESET_TOKEN`), or weak password.</response>
    /// <response code="403">Account is not active or phone is not verified (`ACCOUNT_INACTIVE`).</response>
    /// <response code="429">IP rate limit exceeded.</response>
    [AllowAnonymous]
    [EnableRateLimiting("ResetPasswordPolicy")]
    [HttpPost("reset-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ResetPassword(
        [FromBody] ResetPasswordRequest request,
        CancellationToken cancellationToken)
    {
        await _authService.ResetPasswordAsync(request, cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Rotate a valid refresh token to obtain a new JWT access token and new refresh token.
    /// </summary>
    /// <remarks>
    /// Serialized per user. Presenting an already-revoked refresh token triggers reuse detection and revokes **all** active refresh tokens for that user.
    /// Inactive or unverified accounts are rejected with `403 Forbidden`.
    /// </remarks>
    /// <response code="200">New access token and rotated refresh token issued.</response>
    /// <response code="401">Invalid, expired, or reused refresh token.</response>
    /// <response code="403">Account is not active or phone is not verified (`ACCOUNT_INACTIVE`).</response>
    [AllowAnonymous]
    [EnableRateLimiting("RefreshPolicy")]
    [HttpPost("refresh")]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<AuthResponse>> Refresh(
        [FromBody] RefreshTokenRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _authService.RefreshAsync(request, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Log out the current session by revoking the supplied refresh token.
    /// </summary>
    /// <remarks>
    /// Works with possession of the valid `refreshToken` alone (even if the access JWT has expired or `Authorization` is omitted).
    /// Revokes only the matching refresh token; other active sessions remain active.
    /// Repeated calls with an already-revoked refresh token are idempotent (`204 NoContent`) and do not trigger reuse detection.
    /// Stateless JWT access tokens remain valid until their configured `expiresAt`; clients must delete both tokens from secure storage immediately.
    /// </remarks>
    /// <response code="204">Session refresh token revoked (idempotent).</response>
    /// <response code="400">Validation failed (missing refreshToken).</response>
    [AllowAnonymous]
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(HttpValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Logout(
        [FromBody] LogoutRequest request,
        CancellationToken cancellationToken)
    {
        await _authService.LogoutAsync(request, _currentUser.UserId, cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Get the authenticated user's profile, roles, phone verification status, and selected zone.
    /// </summary>
    /// <remarks>
    /// Requires `Authorization: Bearer &lt;accessToken&gt;`.
    /// Rejects non-active or phone-unverified accounts with `403 Forbidden`.
    /// </remarks>
    /// <response code="200">Authenticated user profile returned.</response>
    /// <response code="401">Missing or invalid Bearer JWT.</response>
    /// <response code="403">Account is not active or phone is not verified (`ACCOUNT_INACTIVE`).</response>
    /// <response code="404">User no longer exists.</response>
    [Authorize]
    [HttpGet("me")]
    [ProducesResponseType(typeof(CurrentUserProfileDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CurrentUserProfileDto>> Me(CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
        {
            return Unauthorized();
        }

        var profile = await _authService.GetCurrentUserAsync(userId, cancellationToken);
        return Ok(profile);
    }
}
