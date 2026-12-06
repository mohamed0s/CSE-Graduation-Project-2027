using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Backend.Api.Middleware;
using Backend.Application.Auth;
using Backend.Domain.Exceptions;
using Backend.Domain.Identity;
using Backend.Infrastructure;
using Backend.Infrastructure.Identity;
using Backend.Infrastructure.Options;
using Backend.Infrastructure.Services;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Backend.UnitTests.Auth;

public class JwtAndSecurityTests
{
    private static JwtOptions CreateValidJwtOptions() => new()
    {
        Secret = "super_secret_test_key_at_least_32_characters_long",
        Issuer = "finda-api",
        Audience = "finda-clients",
        AccessTokenMinutes = 15,
        RefreshTokenDays = 14
    };

    private static OtpOptions CreateValidOtpOptions() => new()
    {
        Secret = "super_secret_otp_hmac_key_at_least_32_chars",
        CodeLength = 6,
        ExpiryMinutes = 5,
        ResendCooldownSeconds = 60,
        MaxAttempts = 5,
        MaxResendsPerHour = 5
    };

    [Fact]
    public void PasswordHashing_ShouldHashAndVerifyWithoutStoringPlaintext()
    {
        var hasher = new PasswordHashingService();
        var user = new User { Id = Guid.NewGuid(), Email = "test@finda.app" };

        var hash = hasher.HashPassword(user, "StrongPass123");
        user.PasswordHash = hash;

        Assert.NotEqual("StrongPass123", hash);
        Assert.True(hasher.VerifyPassword(user, "StrongPass123"));
        Assert.False(hasher.VerifyPassword(user, "WrongPass123"));
    }

    [Fact]
    public void JwtTokenService_ShouldGenerateValidTokenWithRoleClaims_AndHashRefreshAndResetTokens()
    {
        var jwtOptions = CreateValidJwtOptions();
        var resetOptions = new PasswordResetOptions { TokenMinutes = 30 };
        var service = new JwtTokenService(
            Options.Create(jwtOptions),
            Options.Create(resetOptions),
            new SystemDateTimeProvider());
        var user = new User { Id = Guid.NewGuid(), Email = "ahmed@finda.app" };
        var roles = new[] { RoleNames.Customer, RoleNames.GeneralProvider };

        var (accessToken, expiresAt) = service.GenerateAccessToken(user, roles);
        Assert.True(expiresAt > DateTimeOffset.UtcNow);

        var handler = new JwtSecurityTokenHandler();
        var principal = handler.ValidateToken(accessToken, new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Secret))
        }, out _);

        Assert.Equal(user.Id.ToString(), principal.FindFirstValue(ClaimTypes.NameIdentifier));
        Assert.Equal(user.Email, principal.FindFirstValue(ClaimTypes.Email));
        var tokenRoles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        Assert.Contains(RoleNames.Customer, tokenRoles);
        Assert.Contains(RoleNames.GeneralProvider, tokenRoles);

        var rawRefresh = service.GenerateRefreshToken();
        var hash = service.HashRefreshToken(rawRefresh);
        Assert.NotEqual(rawRefresh, hash);
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, service.HashRefreshToken(rawRefresh));

        var rawReset = service.GeneratePasswordResetToken();
        var resetHash = service.HashPasswordResetToken(rawReset);
        Assert.NotEqual(rawReset, resetHash);
        Assert.Equal(64, resetHash.Length);
        Assert.Equal(resetHash, service.HashPasswordResetToken(rawReset));
    }

    [Theory]
    [InlineData("01010122847", true, "+201010122847")]
    [InlineData("011 2345 6789", true, "+201123456789")]
    [InlineData("201234567890", true, "+201234567890")]
    [InlineData("+201555555555", true, "+201555555555")]
    [InlineData("+14155552671", true, "+14155552671")]
    [InlineData("+44 20 7946 0958", true, "+442079460958")]
    [InlineData("12345", false, "")]
    [InlineData("01910122847", false, "")]
    [InlineData("user@example.com", false, "")]
    public void PhoneNumberNormalizer_ShouldNormalizeEgyptianAndInternationalE164(
        string raw,
        bool expectedValid,
        string expectedNormalized)
    {
        var normalizer = new PhoneNumberNormalizer();
        var ok = normalizer.TryNormalize(raw, out var normalized);

        Assert.Equal(expectedValid, ok);
        Assert.Equal(expectedNormalized, normalized);
    }

    [Fact]
    public void HmacOtpService_ShouldGenerate6Digits_AndVerifyBoundToUserAndPhone()
    {
        var otpService = new HmacOtpService(Options.Create(CreateValidOtpOptions()), new SystemDateTimeProvider());
        var userId = Guid.NewGuid();
        var phone = "+201010122847";

        var otp = otpService.GenerateOtp();
        Assert.Equal(6, otp.Length);
        Assert.True(otp.All(char.IsDigit));

        var hash = otpService.HashOtp(userId, phone, otp);
        Assert.Equal(64, hash.Length);
        Assert.NotEqual(otp, hash);

        Assert.True(otpService.VerifyOtp(userId, phone, otp, hash));
        Assert.False(otpService.VerifyOtp(userId, phone, "000000", hash));
        Assert.False(otpService.VerifyOtp(Guid.NewGuid(), phone, otp, hash));
        Assert.False(otpService.VerifyOtp(userId, "+201111111111", otp, hash));
    }

    [Fact]
    public void Validators_ShouldEnforcePhoneOtpAndLoginIdentifierRules()
    {
        var normalizer = new PhoneNumberNormalizer();
        var registerValidator = new RegisterRequestValidator(normalizer);
        var verifyValidator = new VerifyPhoneRequestValidator(normalizer);
        var loginValidator = new LoginRequestValidator(normalizer);

        Assert.False(registerValidator.Validate(new RegisterRequest("bad-email", "weak", "A", "invalid")).IsValid);
        Assert.True(registerValidator.Validate(new RegisterRequest("user@finda.app", "StrongPass123", "Ahmed Ali", "01010122847")).IsValid);

        Assert.False(verifyValidator.Validate(new VerifyPhoneRequest("01010122847", "12ab56")).IsValid);
        Assert.True(verifyValidator.Validate(new VerifyPhoneRequest("01010122847", "123456")).IsValid);

        Assert.True(loginValidator.Validate(new LoginRequest("user@finda.app", "StrongPass123")).IsValid);
        Assert.True(loginValidator.Validate(new LoginRequest("01010122847", "StrongPass123")).IsValid);
        Assert.False(loginValidator.Validate(new LoginRequest("not-an-email-or-phone", "StrongPass123")).IsValid);
    }

    [Theory]
    [InlineData(typeof(NotFoundException), 404)]
    [InlineData(typeof(ConflictException), 409)]
    [InlineData(typeof(ForbiddenException), 403)]
    [InlineData(typeof(UnauthorizedAccessException), 401)]
    [InlineData(typeof(DomainValidationException), 400)]
    public async Task GlobalExceptionHandler_ShouldMapDomainExceptionsToProblemDetails(Type exceptionType, int expectedStatus)
    {
        var handler = new GlobalExceptionHandler(
            NullLogger<GlobalExceptionHandler>.Instance,
            new StubHostEnvironment { EnvironmentName = Environments.Production });

        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var ex = (Exception)Activator.CreateInstance(exceptionType, "test error")!;

        var handled = await handler.TryHandleAsync(context, ex, CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(expectedStatus, context.Response.StatusCode);
    }

    [Fact]
    public async Task GlobalExceptionHandler_ShouldMapRateLimitExceededTo429WithRetryAfter()
    {
        var handler = new GlobalExceptionHandler(
            NullLogger<GlobalExceptionHandler>.Instance,
            new StubHostEnvironment { EnvironmentName = Environments.Production });

        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var ex = new RateLimitExceededException("Cooldown active", 42);

        var handled = await handler.TryHandleAsync(context, ex, CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(429, context.Response.StatusCode);
        Assert.Equal("42", context.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task GlobalExceptionHandler_ShouldReturnValidationProblemDetails()
    {
        var handler = new GlobalExceptionHandler(
            NullLogger<GlobalExceptionHandler>.Instance,
            new StubHostEnvironment { EnvironmentName = Environments.Production });

        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var ex = new ValidationException([new FluentValidation.Results.ValidationFailure("Email", "Invalid email")]);

        var handled = await handler.TryHandleAsync(context, ex, CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(400, context.Response.StatusCode);

        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        var json = await reader.ReadToEndAsync();
        Assert.Contains("\"errors\"", json);
        Assert.Contains("\"email\"", json);
        Assert.Contains("Invalid email", json);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AddInfrastructure_ShouldFailFastWhenConnectionStringMissing(bool isDevelopment)
    {
        var services = new ServiceCollection();
        var emptyConfig = new ConfigurationBuilder().Build();

        Assert.Throws<InvalidOperationException>(() =>
            services.AddInfrastructure(emptyConfig, isDevelopment: isDevelopment));
    }

    [Fact]
    public void InMemoryAuthCooldownStore_ShouldEnforceCooldownAndHourlyCap_AndAllowReset()
    {
        var store = new InMemoryAuthCooldownStore();
        var t0 = DateTimeOffset.UtcNow;

        store.EnsureAllowedAndRecord("otp:+201010122847", t0, cooldownSeconds: 60, maxPerHour: 2);
        Assert.Throws<RateLimitExceededException>(() =>
            store.EnsureAllowedAndRecord("otp:+201010122847", t0.AddSeconds(10), cooldownSeconds: 60, maxPerHour: 2));

        // After reset, immediate retry is allowed and failed attempt didn't consume hourly cap
        store.ResetCooldown("otp:+201010122847");
        store.EnsureAllowedAndRecord("otp:+201010122847", t0.AddSeconds(11), cooldownSeconds: 60, maxPerHour: 2);
        store.EnsureAllowedAndRecord("otp:+201010122847", t0.AddSeconds(80), cooldownSeconds: 60, maxPerHour: 2);

        // 3rd attempt in same hour exceeds maxPerHour = 2
        Assert.Throws<RateLimitExceededException>(() =>
            store.EnsureAllowedAndRecord("otp:+201010122847", t0.AddSeconds(150), cooldownSeconds: 60, maxPerHour: 2));
    }

    [Fact]
    public void AddInfrastructure_InProduction_ShouldWireUnconfiguredProvidersThatRejectCalls()
    {
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = "Host=localhost;Database=finda;Username=finda;Password=test",
                ["Jwt:Secret"] = "super_secret_test_key_at_least_32_characters_long",
                ["Jwt:Issuer"] = "finda-api",
                ["Jwt:Audience"] = "finda-clients",
                ["Otp:Secret"] = "super_secret_otp_hmac_key_at_least_32_chars"
            })
            .Build();

        services.AddInfrastructure(config, isDevelopment: false);
        using var sp = services.BuildServiceProvider();

        Assert.IsType<UnconfiguredSmsProvider>(sp.GetRequiredService<ISmsProvider>());
        Assert.IsType<UnconfiguredEmailSender>(sp.GetRequiredService<IEmailSender>());
        Assert.Null(sp.GetService<IDevOtpStore>());
        Assert.Null(sp.GetService<IDevEmailStore>());
    }

    private sealed class StubHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Backend.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
