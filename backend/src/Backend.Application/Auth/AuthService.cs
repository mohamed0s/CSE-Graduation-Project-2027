using Backend.Application.Common.Interfaces;
using Backend.Domain.Exceptions;
using Backend.Domain.Identity;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Backend.Application.Auth;

public sealed class AuthService : IAuthService
{
    private const int ForgotPasswordCooldownSeconds = 60;
    private const int ForgotPasswordMaxPerHour = 5;

    private readonly IAppDbContext _db;
    private readonly IPasswordHashingService _passwordHasher;
    private readonly ITokenService _tokenService;
    private readonly IPhoneNumberNormalizer _phoneNormalizer;
    private readonly IOtpService _otpService;
    private readonly ISmsProvider _smsProvider;
    private readonly IEmailSender _emailSender;
    private readonly IAuthCooldownStore _cooldownStore;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<AuthService> _logger;
    private readonly IValidator<RegisterRequest> _registerValidator;
    private readonly IValidator<VerifyPhoneRequest> _verifyPhoneValidator;
    private readonly IValidator<ResendOtpRequest> _resendOtpValidator;
    private readonly IValidator<LoginRequest> _loginValidator;
    private readonly IValidator<ForgotPasswordRequest> _forgotPasswordValidator;
    private readonly IValidator<ResetPasswordRequest> _resetPasswordValidator;
    private readonly IValidator<RefreshTokenRequest> _refreshValidator;
    private readonly IValidator<LogoutRequest> _logoutValidator;

    public AuthService(
        IAppDbContext db,
        IPasswordHashingService passwordHasher,
        ITokenService tokenService,
        IPhoneNumberNormalizer phoneNormalizer,
        IOtpService otpService,
        ISmsProvider smsProvider,
        IEmailSender emailSender,
        IAuthCooldownStore cooldownStore,
        IDateTimeProvider clock,
        ILogger<AuthService> logger,
        IValidator<RegisterRequest> registerValidator,
        IValidator<VerifyPhoneRequest> verifyPhoneValidator,
        IValidator<ResendOtpRequest> resendOtpValidator,
        IValidator<LoginRequest> loginValidator,
        IValidator<ForgotPasswordRequest> forgotPasswordValidator,
        IValidator<ResetPasswordRequest> resetPasswordValidator,
        IValidator<RefreshTokenRequest> refreshValidator,
        IValidator<LogoutRequest> logoutValidator)
    {
        _db = db;
        _passwordHasher = passwordHasher;
        _tokenService = tokenService;
        _phoneNormalizer = phoneNormalizer;
        _otpService = otpService;
        _smsProvider = smsProvider;
        _emailSender = emailSender;
        _cooldownStore = cooldownStore;
        _clock = clock;
        _logger = logger;
        _registerValidator = registerValidator;
        _verifyPhoneValidator = verifyPhoneValidator;
        _resendOtpValidator = resendOtpValidator;
        _loginValidator = loginValidator;
        _forgotPasswordValidator = forgotPasswordValidator;
        _resetPasswordValidator = resetPasswordValidator;
        _refreshValidator = refreshValidator;
        _logoutValidator = logoutValidator;
    }

    public async Task<RegisterResponse> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
    {
        await _registerValidator.ValidateAndThrowAsync(request, cancellationToken);

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var normalizedPhone = _phoneNormalizer.NormalizeOrThrow(request.PhoneNumber);
        var now = _clock.UtcNow;

        User user;
        PhoneOtp otpEntity;
        string rawOtp;

        try
        {
            await using var tx = await _db.BeginTransactionAsync(cancellationToken);
            await _db.LockRegistrationScopeAsync(normalizedEmail, normalizedPhone, cancellationToken);

            var matchingUsers = await _db.Users
                .Where(u => u.Email == normalizedEmail || u.PhoneNumber == normalizedPhone)
                .ToListAsync(cancellationToken);

            if (matchingUsers.Count > 1)
            {
                throw new ConflictException("An account with these credentials already exists.");
            }

            if (matchingUsers.Count == 1)
            {
                var existing = matchingUsers[0];
                var isSamePendingUser =
                    existing.Email == normalizedEmail &&
                    existing.PhoneNumber == normalizedPhone &&
                    existing.Status == UserStatus.PENDING_VERIFICATION;

                if (!isSamePendingUser)
                {
                    throw new ConflictException("An account with these credentials already exists.");
                }

                await _db.LockUserForUpdateAsync(existing.Id, cancellationToken);
                await EnsureOtpIssueAllowedAsync(existing.Id, normalizedPhone, now, cancellationToken);
                await InvalidateActiveOtpsAsync(existing.Id, normalizedPhone, now, cancellationToken);

                existing.FullName = request.FullName.Trim();
                existing.PasswordHash = _passwordHasher.HashPassword(existing, request.Password);
                existing.UpdatedAt = now;

                user = existing;
            }
            else
            {
                var customerRole = await _db.Roles
                    .FirstOrDefaultAsync(r => r.Name == RoleNames.Customer, cancellationToken);

                if (customerRole is null)
                {
                    customerRole = new Role
                    {
                        Id = Guid.NewGuid(),
                        Name = RoleNames.Customer,
                        Description = "Standard FINDA customer role"
                    };
                    _db.Roles.Add(customerRole);
                }

                user = new User
                {
                    Id = Guid.NewGuid(),
                    Email = normalizedEmail,
                    FullName = request.FullName.Trim(),
                    PhoneNumber = normalizedPhone,
                    PhoneVerifiedAt = null,
                    Status = UserStatus.PENDING_VERIFICATION,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                user.PasswordHash = _passwordHasher.HashPassword(user, request.Password);

                _db.Users.Add(user);
                _db.UserRoles.Add(new UserRole
                {
                    UserId = user.Id,
                    RoleId = customerRole.Id,
                    AssignedAt = now
                });
                _db.CustomerProfiles.Add(new CustomerProfile
                {
                    Id = Guid.NewGuid(),
                    UserId = user.Id,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }

            rawOtp = _otpService.GenerateOtp();
            otpEntity = new PhoneOtp
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                PhoneNumber = normalizedPhone,
                OtpHash = _otpService.HashOtp(user.Id, normalizedPhone, rawOtp),
                ExpiresAt = _otpService.GetOtpExpiry(),
                ResendAvailableAt = _otpService.GetResendAvailableAt(),
                Attempts = 0,
                MaxAttempts = _otpService.MaxAttempts,
                DeliveryFailed = false,
                CreatedAt = now
            };

            _db.PhoneOtps.Add(otpEntity);
            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (_db.IsUniqueConstraintViolation(ex))
        {
            throw new ConflictException("An account with these credentials already exists.");
        }

        _cooldownStore.EnsureAllowedAndRecord(OtpCooldownKey(normalizedPhone), now, 0, _otpService.MaxResendsPerHour + 1);
        await DispatchOtpSafelyAsync(otpEntity.Id, user.Id, normalizedPhone, rawOtp, otpEntity.ExpiresAt - now, cancellationToken);

        return new RegisterResponse(
            user.Id,
            normalizedPhone,
            user.Status.ToString(),
            otpEntity.ExpiresAt,
            otpEntity.ResendAvailableAt);
    }

    public async Task<AuthResponse> VerifyPhoneAsync(VerifyPhoneRequest request, CancellationToken cancellationToken = default)
    {
        await _verifyPhoneValidator.ValidateAndThrowAsync(request, cancellationToken);

        var normalizedPhone = _phoneNormalizer.NormalizeOrThrow(request.PhoneNumber);
        var now = _clock.UtcNow;

        await using var tx = await _db.BeginTransactionAsync(cancellationToken);
        await _db.LockPhoneScopeAsync(normalizedPhone, cancellationToken);

        var user = await _db.Users
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.PhoneNumber == normalizedPhone, cancellationToken);

        if (user is null)
        {
            throw new UnauthorizedAccessException("Invalid verification code.");
        }

        await _db.LockUserForUpdateAsync(user.Id, cancellationToken);

        if (user.Status is UserStatus.SUSPENDED or UserStatus.DELETED)
        {
            throw new ForbiddenException("This account is not active.", "ACCOUNT_INACTIVE");
        }

        // Enumeration-safe: already-verified accounts return the same generic invalid-code response.
        if (user.Status == UserStatus.ACTIVE && user.PhoneVerifiedAt is not null)
        {
            throw new UnauthorizedAccessException("Invalid verification code.");
        }

        var activeOtp = await _db.PhoneOtps
            .FirstOrDefaultAsync(o =>
                o.UserId == user.Id &&
                o.PhoneNumber == normalizedPhone &&
                o.ConsumedAt == null &&
                o.InvalidatedAt == null,
                cancellationToken);

        if (activeOtp is null)
        {
            var latestOtp = await _db.PhoneOtps
                .AsNoTracking()
                .Where(o => o.UserId == user.Id && o.PhoneNumber == normalizedPhone)
                .OrderByDescending(o => o.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);

            if (latestOtp is not null && latestOtp.ConsumedAt is null && latestOtp.Attempts >= latestOtp.MaxAttempts)
            {
                throw new DomainValidationException(
                    "Maximum verification attempts exceeded. Please request a new code.",
                    "OTP_MAX_ATTEMPTS");
            }

            throw new UnauthorizedAccessException("Invalid verification code.");
        }

        if (activeOtp.ExpiresAt <= now)
        {
            activeOtp.InvalidatedAt = now;
            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            throw new DomainValidationException("Verification code has expired. Please request a new code.", "OTP_EXPIRED");
        }

        var isValid = _otpService.VerifyOtp(user.Id, normalizedPhone, request.Otp, activeOtp.OtpHash);
        if (!isValid)
        {
            activeOtp.Attempts += 1;
            if (activeOtp.Attempts >= activeOtp.MaxAttempts)
            {
                activeOtp.InvalidatedAt = now;
                await _db.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);
                throw new DomainValidationException("Maximum verification attempts exceeded. Please request a new code.", "OTP_MAX_ATTEMPTS");
            }

            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            throw new UnauthorizedAccessException("Invalid verification code.");
        }

        activeOtp.ConsumedAt = now;
        user.PhoneVerifiedAt = now;
        user.Status = UserStatus.ACTIVE;
        user.UpdatedAt = now;

        var roles = user.UserRoles.Select(ur => ur.Role.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var (accessToken, expiresAt) = _tokenService.GenerateAccessToken(user, roles);

        var rawRefreshToken = _tokenService.GenerateRefreshToken();
        _db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = _tokenService.HashRefreshToken(rawRefreshToken),
            ExpiresAt = _tokenService.GetRefreshTokenExpiry(),
            CreatedAt = now
        });

        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        return new AuthResponse(
            accessToken,
            expiresAt,
            rawRefreshToken,
            new AuthUserDto(user.Id, user.Email, user.FullName, roles));
    }

    public async Task<ResendOtpResponse> ResendOtpAsync(ResendOtpRequest request, CancellationToken cancellationToken = default)
    {
        await _resendOtpValidator.ValidateAndThrowAsync(request, cancellationToken);

        var normalizedPhone = _phoneNormalizer.NormalizeOrThrow(request.PhoneNumber);
        var now = _clock.UtcNow;
        const string publicMessage = "If an unverified account exists for this phone number, a verification code has been sent.";

        // Enumeration-safe: enforce cooldown & hourly cap identically regardless of account state.
        _cooldownStore.EnsureAllowedAndRecord(
            OtpCooldownKey(normalizedPhone),
            now,
            _otpService.ResendCooldownSeconds,
            _otpService.MaxResendsPerHour);

        Guid? otpId = null;
        Guid? userId = null;
        string? rawOtp = null;
        DateTimeOffset resendAvailableAt = _otpService.GetResendAvailableAt();
        DateTimeOffset expiresAt = _otpService.GetOtpExpiry();

        await using (var tx = await _db.BeginTransactionAsync(cancellationToken))
        {
            await _db.LockPhoneScopeAsync(normalizedPhone, cancellationToken);

            var user = await _db.Users
                .FirstOrDefaultAsync(u => u.PhoneNumber == normalizedPhone, cancellationToken);

            if (user is not null && user.Status == UserStatus.PENDING_VERIFICATION)
            {
                await _db.LockUserForUpdateAsync(user.Id, cancellationToken);
                await EnsureOtpIssueAllowedAsync(user.Id, normalizedPhone, now, cancellationToken);
                await InvalidateActiveOtpsAsync(user.Id, normalizedPhone, now, cancellationToken);

                rawOtp = _otpService.GenerateOtp();
                var otpEntity = new PhoneOtp
                {
                    Id = Guid.NewGuid(),
                    UserId = user.Id,
                    PhoneNumber = normalizedPhone,
                    OtpHash = _otpService.HashOtp(user.Id, normalizedPhone, rawOtp),
                    ExpiresAt = expiresAt,
                    ResendAvailableAt = resendAvailableAt,
                    Attempts = 0,
                    MaxAttempts = _otpService.MaxAttempts,
                    DeliveryFailed = false,
                    CreatedAt = now
                };

                _db.PhoneOtps.Add(otpEntity);
                await _db.SaveChangesAsync(cancellationToken);

                otpId = otpEntity.Id;
                userId = user.Id;
            }

            await tx.CommitAsync(cancellationToken);
        }

        if (otpId.HasValue && userId.HasValue && rawOtp is not null)
        {
            await DispatchOtpSafelyAsync(otpId.Value, userId.Value, normalizedPhone, rawOtp, expiresAt - now, cancellationToken);
        }

        return new ResendOtpResponse(publicMessage, resendAvailableAt);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        await _loginValidator.ValidateAndThrowAsync(request, cancellationToken);

        var now = _clock.UtcNow;
        var trimmed = request.Identifier.Trim();
        string normalizedIdentifier;
        User? user;

        if (trimmed.Contains('@'))
        {
            normalizedIdentifier = trimmed.ToLowerInvariant();
            _cooldownStore.EnsureNotLocked($"login-fail:{normalizedIdentifier}", now);
            user = await _db.Users
                .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                .FirstOrDefaultAsync(u => u.Email == normalizedIdentifier, cancellationToken);
        }
        else
        {
            normalizedIdentifier = _phoneNormalizer.NormalizeOrThrow(trimmed);
            _cooldownStore.EnsureNotLocked($"login-fail:{normalizedIdentifier}", now);
            user = await _db.Users
                .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                .FirstOrDefaultAsync(u => u.PhoneNumber == normalizedIdentifier, cancellationToken);
        }

        if (user is not null)
        {
            _cooldownStore.EnsureNotLocked($"login-fail:user:{user.Id}", now);
        }

        if (user is null || !_passwordHasher.VerifyPassword(user, request.Password))
        {
            _cooldownStore.RecordFailure($"login-fail:{normalizedIdentifier}", now, failureThreshold: 5, lockoutSeconds: 60);
            if (user is not null)
            {
                _cooldownStore.RecordFailure($"login-fail:user:{user.Id}", now, failureThreshold: 5, lockoutSeconds: 60);
            }
            throw new UnauthorizedAccessException("Invalid credentials.");
        }

        _cooldownStore.ResetCooldown($"login-fail:{normalizedIdentifier}");
        _cooldownStore.ResetCooldown($"login-fail:user:{user.Id}");
        _cooldownStore.ResetCooldown($"login-fail:{user.Email}");
        _cooldownStore.ResetCooldown($"login-fail:{user.PhoneNumber}");

        if (user.Status == UserStatus.PENDING_VERIFICATION || user.PhoneVerifiedAt is null)
        {
            throw new ForbiddenException("Phone number must be verified before logging in.", "PHONE_NOT_VERIFIED");
        }

        if (user.Status != UserStatus.ACTIVE)
        {
            throw new ForbiddenException("This account is not active.", "ACCOUNT_INACTIVE");
        }

        var roles = user.UserRoles.Select(ur => ur.Role.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var (accessToken, expiresAt) = _tokenService.GenerateAccessToken(user, roles);

        var rawRefreshToken = _tokenService.GenerateRefreshToken();
        var refreshTokenEntity = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = _tokenService.HashRefreshToken(rawRefreshToken),
            ExpiresAt = _tokenService.GetRefreshTokenExpiry(),
            CreatedAt = _clock.UtcNow
        };

        _db.RefreshTokens.Add(refreshTokenEntity);
        await _db.SaveChangesAsync(cancellationToken);

        return new AuthResponse(
            accessToken,
            expiresAt,
            rawRefreshToken,
            new AuthUserDto(user.Id, user.Email, user.FullName, roles));
    }

    public async Task<ForgotPasswordResponse> ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken cancellationToken = default)
    {
        await _forgotPasswordValidator.ValidateAndThrowAsync(request, cancellationToken);

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var now = _clock.UtcNow;
        const string publicMessage = "If an active account exists for this email, password reset instructions have been sent.";

        // Per-normalized-email cooldown & hourly cap independent of account existence.
        _cooldownStore.EnsureAllowedAndRecord(
            ForgotPasswordCooldownKey(normalizedEmail),
            now,
            ForgotPasswordCooldownSeconds,
            ForgotPasswordMaxPerHour);

        var user = await _db.Users
            .FirstOrDefaultAsync(u => u.Email == normalizedEmail, cancellationToken);

        string? rawToken = null;
        DateTimeOffset expiresAt = _tokenService.GetPasswordResetTokenExpiry();

        if (user is not null && user.Status == UserStatus.ACTIVE && user.PhoneVerifiedAt is not null)
        {
            await using var tx = await _db.BeginTransactionAsync(cancellationToken);
            await _db.LockUserForUpdateAsync(user.Id, cancellationToken);

            var activeResetTokens = await _db.PasswordResetTokens
                .Where(t => t.UserId == user.Id && t.UsedAt == null && t.ExpiresAt > now)
                .ToListAsync(cancellationToken);

            foreach (var existingToken in activeResetTokens)
            {
                existingToken.ExpiresAt = now;
            }

            rawToken = _tokenService.GeneratePasswordResetToken();
            _db.PasswordResetTokens.Add(new PasswordResetToken
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                TokenHash = _tokenService.HashPasswordResetToken(rawToken),
                ExpiresAt = expiresAt,
                CreatedAt = now
            });

            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }

        if (user is not null && rawToken is not null)
        {
            try
            {
                await _emailSender.SendPasswordResetAsync(user.Email, user.FullName, rawToken, expiresAt - now, cancellationToken);
            }
            catch (Exception ex)
            {
                // Do not leak email dispatch failure as account-existence signal; reset cooldown so user can retry.
                _logger.LogError(ex, "Failed to dispatch password reset email for UserId={UserId}", user.Id);
                _cooldownStore.ResetCooldown(ForgotPasswordCooldownKey(normalizedEmail));
            }
        }

        return new ForgotPasswordResponse(publicMessage);
    }

    public async Task ResetPasswordAsync(ResetPasswordRequest request, CancellationToken cancellationToken = default)
    {
        await _resetPasswordValidator.ValidateAndThrowAsync(request, cancellationToken);

        var now = _clock.UtcNow;
        var tokenHash = _tokenService.HashPasswordResetToken(request.Token);

        await using var tx = await _db.BeginTransactionAsync(cancellationToken);

        var consumedCount = await _db.TryConsumePasswordResetTokenAsync(tokenHash, now, cancellationToken);
        if (consumedCount != 1)
        {
            throw new DomainValidationException("Invalid or expired password reset token.", "INVALID_RESET_TOKEN");
        }

        var resetToken = await _db.PasswordResetTokens
            .Include(t => t.User)
            .FirstAsync(t => t.TokenHash == tokenHash, cancellationToken);

        await _db.LockUserForUpdateAsync(resetToken.UserId, cancellationToken);

        var user = resetToken.User;
        if (user.Status != UserStatus.ACTIVE || user.PhoneVerifiedAt is null)
        {
            throw new ForbiddenException("This account is not eligible for password reset.", "ACCOUNT_INACTIVE");
        }

        user.PasswordHash = _passwordHasher.HashPassword(user, request.NewPassword);
        user.UpdatedAt = now;

        var activeRefreshTokens = await _db.RefreshTokens
            .Where(rt => rt.UserId == user.Id && rt.RevokedAt == null)
            .ToListAsync(cancellationToken);

        foreach (var rt in activeRefreshTokens)
        {
            rt.RevokedAt = now;
        }

        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<AuthResponse> RefreshAsync(RefreshTokenRequest request, CancellationToken cancellationToken = default)
    {
        await _refreshValidator.ValidateAndThrowAsync(request, cancellationToken);

        var now = _clock.UtcNow;
        var incomingHash = _tokenService.HashRefreshToken(request.RefreshToken);

        var tokenUserId = await _db.RefreshTokens
            .AsNoTracking()
            .Where(rt => rt.TokenHash == incomingHash)
            .Select(rt => (Guid?)rt.UserId)
            .FirstOrDefaultAsync(cancellationToken);

        if (tokenUserId is null)
        {
            throw new UnauthorizedAccessException("Invalid refresh token.");
        }

        await using var tx = await _db.BeginTransactionAsync(cancellationToken);
        await _db.LockUserForUpdateAsync(tokenUserId.Value, cancellationToken);

        var existingToken = await _db.RefreshTokens
            .Include(rt => rt.User)
            .ThenInclude(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(rt => rt.TokenHash == incomingHash, cancellationToken);

        if (existingToken is null)
        {
            throw new UnauthorizedAccessException("Invalid refresh token.");
        }

        // Reuse detection: if an already-revoked token is presented, revoke all active tokens for this user
        if (existingToken.RevokedAt is not null)
        {
            var activeTokens = await _db.RefreshTokens
                .Where(rt => rt.UserId == existingToken.UserId && rt.RevokedAt == null)
                .ToListAsync(cancellationToken);

            foreach (var token in activeTokens)
            {
                token.RevokedAt = now;
            }

            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            throw new UnauthorizedAccessException("Refresh token reuse detected. All sessions have been revoked.");
        }

        if (existingToken.ExpiresAt <= now)
        {
            throw new UnauthorizedAccessException("Refresh token has expired.");
        }

        var user = existingToken.User;
        if (user.Status != UserStatus.ACTIVE || user.PhoneVerifiedAt is null)
        {
            throw new ForbiddenException("This account is not active.", "ACCOUNT_INACTIVE");
        }

        var newRawRefreshToken = _tokenService.GenerateRefreshToken();
        var newRefreshTokenEntity = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = _tokenService.HashRefreshToken(newRawRefreshToken),
            ExpiresAt = _tokenService.GetRefreshTokenExpiry(),
            CreatedAt = now
        };

        existingToken.RevokedAt = now;
        existingToken.ReplacedByTokenId = newRefreshTokenEntity.Id;

        _db.RefreshTokens.Add(newRefreshTokenEntity);
        await _db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        var roles = user.UserRoles.Select(ur => ur.Role.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var (accessToken, expiresAt) = _tokenService.GenerateAccessToken(user, roles);

        return new AuthResponse(
            accessToken,
            expiresAt,
            newRawRefreshToken,
            new AuthUserDto(user.Id, user.Email, user.FullName, roles));
    }

    public async Task LogoutAsync(LogoutRequest request, Guid? authenticatedUserId = null, CancellationToken cancellationToken = default)
    {
        await _logoutValidator.ValidateAndThrowAsync(request, cancellationToken);

        var tokenHash = _tokenService.HashRefreshToken(request.RefreshToken);
        var token = await _db.RefreshTokens
            .FirstOrDefaultAsync(
                rt => rt.TokenHash == tokenHash && (!authenticatedUserId.HasValue || rt.UserId == authenticatedUserId.Value),
                cancellationToken);

        if (token is not null && token.RevokedAt is null)
        {
            token.RevokedAt = _clock.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<CurrentUserProfileDto> GetCurrentUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _db.Users
            .AsNoTracking()
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .Include(u => u.CustomerProfile)
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (user is null)
        {
            throw new NotFoundException("User not found.");
        }

        if (user.Status != UserStatus.ACTIVE || user.PhoneVerifiedAt is null)
        {
            throw new ForbiddenException("This account is not active.", "ACCOUNT_INACTIVE");
        }

        var roles = user.UserRoles.Select(ur => ur.Role.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        return new CurrentUserProfileDto(
            user.Id,
            user.Email,
            user.FullName,
            user.PhoneNumber,
            user.Status.ToString(),
            roles,
            user.CustomerProfile?.SelectedZoneId,
            user.CustomerProfile?.DefaultAddress,
            user.PhoneVerifiedAt);
    }

    private async Task EnsureOtpIssueAllowedAsync(
        Guid userId,
        string normalizedPhone,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var activeOtp = await _db.PhoneOtps
            .FirstOrDefaultAsync(o =>
                (o.UserId == userId || o.PhoneNumber == normalizedPhone) &&
                o.ConsumedAt == null &&
                o.InvalidatedAt == null,
                cancellationToken);

        if (activeOtp is not null && activeOtp.ResendAvailableAt > now)
        {
            var remainingSeconds = (int)Math.Ceiling((activeOtp.ResendAvailableAt - now).TotalSeconds);
            throw new RateLimitExceededException(
                $"Please wait {remainingSeconds} seconds before requesting another OTP.",
                remainingSeconds);
        }

        var windowStart = now.AddHours(-1);
        var recentSuccessfulCount = await _db.PhoneOtps
            .CountAsync(o => o.PhoneNumber == normalizedPhone && o.CreatedAt >= windowStart && !o.DeliveryFailed, cancellationToken);

        if (recentSuccessfulCount >= _otpService.MaxResendsPerHour)
        {
            throw new RateLimitExceededException(
                "Maximum OTP requests per hour exceeded. Please try again later.",
                3600);
        }
    }

    private async Task InvalidateActiveOtpsAsync(
        Guid userId,
        string normalizedPhone,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var activeOtps = await _db.PhoneOtps
            .Where(o =>
                (o.UserId == userId || o.PhoneNumber == normalizedPhone) &&
                o.ConsumedAt == null &&
                o.InvalidatedAt == null)
            .ToListAsync(cancellationToken);

        foreach (var otp in activeOtps)
        {
            otp.InvalidatedAt = now;
        }
    }

    private async Task DispatchOtpSafelyAsync(
        Guid otpId,
        Guid userId,
        string normalizedPhone,
        string rawOtp,
        TimeSpan expiresIn,
        CancellationToken cancellationToken)
    {
        try
        {
            await _smsProvider.SendOtpAsync(normalizedPhone, rawOtp, expiresIn, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to dispatch verification OTP for UserId={UserId}", userId);

            _cooldownStore.ResetCooldown(OtpCooldownKey(normalizedPhone));

            // Clear resend cooldown & exclude failed delivery from hourly quota.
            var otp = await _db.PhoneOtps.FirstOrDefaultAsync(o => o.Id == otpId, CancellationToken.None);
            if (otp is not null)
            {
                otp.ResendAvailableAt = _clock.UtcNow;
                otp.DeliveryFailed = true;
                await _db.SaveChangesAsync(CancellationToken.None);
            }

            throw new ExternalServiceException("Unable to send verification code at this time.", ex);
        }
    }

    private static string OtpCooldownKey(string normalizedPhone) => $"otp:{normalizedPhone}";
    private static string ForgotPasswordCooldownKey(string normalizedEmail) => $"pwd-reset:{normalizedEmail}";
}
