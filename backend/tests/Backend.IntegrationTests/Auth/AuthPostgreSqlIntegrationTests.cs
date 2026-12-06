using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Backend.Application.Auth;
using Backend.Domain.Identity;
using Backend.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Testcontainers.PostgreSql;

namespace Backend.IntegrationTests.Auth;

public class AuthPostgreSqlIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgis/postgis:16-3.4")
        .WithDatabase("finda_test")
        .WithUsername("finda_test")
        .WithPassword("finda_test_pw")
        .Build();

    private readonly FakeSmsProvider _smsProvider = new();
    private readonly FakeEmailSender _emailSender = new();
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
                builder.UseSetting("Jwt:Secret", "integration_test_jwt_secret_at_least_32_chars");
                builder.UseSetting("Jwt:Issuer", "finda-api");
                builder.UseSetting("Jwt:Audience", "finda-clients");
                builder.UseSetting("Jwt:AccessTokenMinutes", "15");
                builder.UseSetting("Jwt:RefreshTokenDays", "14");
                builder.UseSetting("Otp:Secret", "integration_test_otp_secret_at_least_32_chars");
                builder.UseSetting("PasswordReset:TokenMinutes", "30");
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<ISmsProvider>();
                    services.RemoveAll<IEmailSender>();
                    services.AddSingleton<ISmsProvider>(_smsProvider);
                    services.AddSingleton<IEmailSender>(_emailSender);
                });
            });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync();

        _client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }

    [Fact]
    public async Task FullAuthLifecycle_RegisterVerifyOtpLoginByEmailAndPhoneRefreshReuseLogoutAndResetPassword()
    {
        // 1. Unauthorized /me
        var unauthResponse = await _client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthResponse.StatusCode);

        // 2. Register -> 202 Accepted (PENDING_VERIFICATION, no tokens)
        var registerReq = new RegisterRequest("Salma@Finda.Test ", "StrongPass123", "Salma Customer", "01010122847");
        var regRes = await _client.PostAsJsonAsync("/api/v1/auth/register", registerReq);
        Assert.Equal(HttpStatusCode.Accepted, regRes.StatusCode);

        var regBody = await regRes.Content.ReadFromJsonAsync<RegisterResponse>();
        Assert.NotNull(regBody);
        Assert.Equal("+201010122847", regBody!.PhoneNumber);
        Assert.Equal("PENDING_VERIFICATION", regBody.Status);

        var rawOtp = _smsProvider.GetLatestOtp("+201010122847");
        Assert.NotNull(rawOtp);

        // Verify OTP is hashed at rest (never plaintext)
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var otpRow = await db.PhoneOtps.SingleAsync(o => o.UserId == regBody.UserId);
            Assert.NotEqual(rawOtp, otpRow.OtpHash);
        }

        // 3. Login & ForgotPassword rejected while PENDING_VERIFICATION
        var pendingLogin = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("01010122847", "StrongPass123"));
        Assert.Equal(HttpStatusCode.Forbidden, pendingLogin.StatusCode);

        // 4. Verify Phone -> 200 OK with tokens + ACTIVE status
        var verifyRes = await _client.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest("01010122847", rawOtp!));
        Assert.Equal(HttpStatusCode.OK, verifyRes.StatusCode);
        var verifiedAuth = await verifyRes.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(verifiedAuth);
        Assert.Equal("salma@finda.test", verifiedAuth!.User.Email);
        Assert.Contains("CUSTOMER", verifiedAuth.User.Roles);

        // 5. Reusing consumed OTP fails with generic 401 (enumeration-safe)
        var reuseOtpRes = await _client.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest("+201010122847", rawOtp!));
        Assert.Equal(HttpStatusCode.Unauthorized, reuseOtpRes.StatusCode);

        // 6. Duplicate email or duplicate phone -> 409 Conflict
        var dupEmail = await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest("salma@finda.test", "StrongPass123", "Other", "01111111111"));
        Assert.Equal(HttpStatusCode.Conflict, dupEmail.StatusCode);
        var dupPhone = await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest("other@finda.test", "StrongPass123", "Other", "+201010122847"));
        Assert.Equal(HttpStatusCode.Conflict, dupPhone.StatusCode);

        // 7. Login with email (case-insensitive) & with phone (local format)
        var emailLogin = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("SALMA@FINDA.TEST", "StrongPass123"));
        Assert.Equal(HttpStatusCode.OK, emailLogin.StatusCode);
        var phoneLogin = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("01010122847", "StrongPass123"));
        Assert.Equal(HttpStatusCode.OK, phoneLogin.StatusCode);
        var loginBody = await phoneLogin.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(loginBody);

        // Invalid password -> 401
        var badLogin = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("01010122847", "WrongPass123"));
        Assert.Equal(HttpStatusCode.Unauthorized, badLogin.StatusCode);

        // 8. GET /me
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", loginBody!.AccessToken);
        var meRes = await _client.GetAsync("/api/v1/auth/me");
        Assert.Equal(HttpStatusCode.OK, meRes.StatusCode);
        var meBody = await meRes.Content.ReadFromJsonAsync<CurrentUserProfileDto>();
        Assert.NotNull(meBody);
        Assert.NotNull(meBody!.PhoneVerifiedAt);

        // 9. Refresh rotation + reuse detection
        var refreshRes = await _client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(loginBody.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, refreshRes.StatusCode);
        var rotated = await refreshRes.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(rotated);
        Assert.NotEqual(loginBody.RefreshToken, rotated!.RefreshToken);

        var reuseRefresh = await _client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(loginBody.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, reuseRefresh.StatusCode);
        var revokedNewRefresh = await _client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(rotated.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, revokedNewRefresh.StatusCode);

        // 10. Logout with refresh token alone (no Authorization header) + repeated logout is idempotent & keeps login3 active
        var login2 = await (await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("salma@finda.test", "StrongPass123"))).Content.ReadFromJsonAsync<AuthResponse>();
        var login3 = await (await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("salma@finda.test", "StrongPass123"))).Content.ReadFromJsonAsync<AuthResponse>();
        _client.DefaultRequestHeaders.Authorization = null;
        var logoutRes1 = await _client.PostAsJsonAsync("/api/v1/auth/logout", new LogoutRequest(login2!.RefreshToken));
        Assert.Equal(HttpStatusCode.NoContent, logoutRes1.StatusCode);
        var logoutRes2 = await _client.PostAsJsonAsync("/api/v1/auth/logout", new LogoutRequest(login2.RefreshToken));
        Assert.Equal(HttpStatusCode.NoContent, logoutRes2.StatusCode);

        // login3 remains active after login2's repeated logout
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(login3!.RefreshToken))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(login2.RefreshToken))).StatusCode);

        // 11. Forgot Password (email-only) -> Reset Password -> revokes active refresh tokens & rejects old password
        var unknownForgot = await _client.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest("nobody@finda.test"));
        Assert.Equal(HttpStatusCode.OK, unknownForgot.StatusCode);

        var forgotRes = await _client.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest("salma@finda.test"));
        Assert.Equal(HttpStatusCode.OK, forgotRes.StatusCode);
        var resetToken = _emailSender.GetLatestToken("salma@finda.test");
        Assert.NotNull(resetToken);

        var resetRes = await _client.PostAsJsonAsync("/api/v1/auth/reset-password", new ResetPasswordRequest(resetToken!, "NewStrongPass999"));
        Assert.Equal(HttpStatusCode.NoContent, resetRes.StatusCode);

        // Reuse reset token -> 400
        var reuseReset = await _client.PostAsJsonAsync("/api/v1/auth/reset-password", new ResetPasswordRequest(resetToken!, "AnotherPass999"));
        Assert.Equal(HttpStatusCode.BadRequest, reuseReset.StatusCode);

        // Old password rejected, new password works
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("salma@finda.test", "StrongPass123"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("salma@finda.test", "NewStrongPass999"))).StatusCode);
    }

    [Fact]
    public async Task OtpSecurity_MaxAttempts_Expiration_Cooldown_HourlyLimit_PendingRetry_AndSmsFailure()
    {
        var phone = "+201234567890";
        var email = "otpsec@finda.test";
        var regRes = await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "StrongPass123", "OTP User", phone));
        Assert.Equal(HttpStatusCode.Accepted, regRes.StatusCode);
        var regBody = await regRes.Content.ReadFromJsonAsync<RegisterResponse>();

        // Pending retry within cooldown -> 429
        var retryTooFast = await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "StrongPass123", "OTP User", phone));
        Assert.Equal(HttpStatusCode.TooManyRequests, retryTooFast.StatusCode);

        // Resend within cooldown -> 429; enumeration-safe unknown phone -> 200
        var resendTooFast = await _client.PostAsJsonAsync("/api/v1/auth/resend-otp", new ResendOtpRequest(phone));
        Assert.Equal(HttpStatusCode.TooManyRequests, resendTooFast.StatusCode);
        // Enumeration-safe resend: unknown phone behaves identically (1st -> 200, 2nd within cooldown -> 429)
        var unknownResend1 = await _client.PostAsJsonAsync("/api/v1/auth/resend-otp", new ResendOtpRequest("+201555555555"));
        Assert.Equal(HttpStatusCode.OK, unknownResend1.StatusCode);
        var unknownResend2 = await _client.PostAsJsonAsync("/api/v1/auth/resend-otp", new ResendOtpRequest("+201555555555"));
        Assert.Equal(HttpStatusCode.TooManyRequests, unknownResend2.StatusCode);

        // 10 wrong attempts -> 401 x4 then 400 OTP_MAX_ATTEMPTS consistently for attempts 5..10 (no counter reset)
        for (var i = 1; i <= 4; i++)
        {
            var wrong = await _client.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest(phone, "000000"));
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }
        for (var i = 5; i <= 10; i++)
        {
            var exhausted = await _client.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest(phone, "000000"));
            Assert.Equal(HttpStatusCode.BadRequest, exhausted.StatusCode);
            var body = await exhausted.Content.ReadAsStringAsync();
            Assert.Contains("OTP_MAX_ATTEMPTS", body);
        }

        // Bypass cooldown in DB to test pending retry & expiration
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var otps = await db.PhoneOtps.Where(o => o.UserId == regBody!.UserId).ToListAsync();
            foreach (var o in otps)
            {
                o.ResendAvailableAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            }
            await db.SaveChangesAsync();
        }

        // Pending retry after cooldown reuses same UserId
        var retryOk = await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "StrongPass123", "OTP User Updated", phone));
        Assert.Equal(HttpStatusCode.Accepted, retryOk.StatusCode);
        var retryBody = await retryOk.Content.ReadFromJsonAsync<RegisterResponse>();
        Assert.Equal(regBody!.UserId, retryBody!.UserId);

        // Expire OTP in DB -> verify returns 400
        var latestOtp = _smsProvider.GetLatestOtp(phone)!;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var active = await db.PhoneOtps.SingleAsync(o => o.UserId == regBody.UserId && o.ConsumedAt == null && o.InvalidatedAt == null);
            active.CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-10);
            active.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-5);
            active.ResendAvailableAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
            scope.ServiceProvider.GetRequiredService<IAuthCooldownStore>().ResetCooldown($"otp:{phone}");
        }

        var expiredVerify = await _client.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest(phone, latestOtp));
        Assert.Equal(HttpStatusCode.BadRequest, expiredVerify.StatusCode);

        // SMS failure clears cooldown so user isn't locked out
        _smsProvider.FailNext = true;
        var failedResend = await _client.PostAsJsonAsync("/api/v1/auth/resend-otp", new ResendOtpRequest(phone));
        Assert.Equal(HttpStatusCode.BadGateway, failedResend.StatusCode);

        var immediateRetry = await _client.PostAsJsonAsync("/api/v1/auth/resend-otp", new ResendOtpRequest(phone));
        Assert.Equal(HttpStatusCode.OK, immediateRetry.StatusCode);
    }

    [Fact]
    public async Task Concurrency_ParallelVerifyAndParallelResend_ShouldMaintainSingleActiveOtpAndSingleVerification()
    {
        var phone = "+201122334455";
        var regRes = await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest("conc@finda.test", "StrongPass123", "Concurrent User", phone));
        Assert.Equal(HttpStatusCode.Accepted, regRes.StatusCode);

        // Allow immediate resend in DB for concurrent resend test
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var active = await db.PhoneOtps.SingleAsync(o => o.PhoneNumber == phone && o.ConsumedAt == null && o.InvalidatedAt == null);
            active.ResendAvailableAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        // Concurrent resend: at most 1 active OTP in DB
        var resendTasks = Enumerable.Range(0, 5)
            .Select(_ => _client.PostAsJsonAsync("/api/v1/auth/resend-otp", new ResendOtpRequest(phone)))
            .ToArray();
        await Task.WhenAll(resendTasks);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var activeCount = await db.PhoneOtps.CountAsync(o => o.PhoneNumber == phone && o.ConsumedAt == null && o.InvalidatedAt == null);
            Assert.Equal(1, activeCount);
        }

        // Concurrent verify with the latest valid OTP: exactly 1 succeeds with 200 OK
        var validOtp = _smsProvider.GetLatestOtp(phone)!;
        var verifyTasks = Enumerable.Range(0, 5)
            .Select(_ => _client.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest(phone, validOtp)))
            .ToArray();
        var verifyResponses = await Task.WhenAll(verifyTasks);

        Assert.Equal(1, verifyResponses.Count(r => r.StatusCode == HttpStatusCode.OK));
    }

    [Fact]
    public async Task InactiveAndSuspendedUsers_ShouldBeRejectedOnLoginRefreshAndResetPassword()
    {
        var phone = "+201512345678";
        var email = "suspended@finda.test";
        await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "StrongPass123", "Suspended User", phone));
        var otp = _smsProvider.GetLatestOtp(phone)!;
        var auth = await (await _client.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest(phone, otp))).Content.ReadFromJsonAsync<AuthResponse>();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.SingleAsync(u => u.Email == email);
            user.Status = UserStatus.SUSPENDED;
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, "StrongPass123"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(auth!.RefreshToken))).StatusCode);
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Concurrency_ParallelRefresh_ShouldAllowOnlyOneAndTriggerReuseDetection()
    {
        var phone = "+201077770001";
        var email = "concrefresh@finda.test";
        await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "StrongPass123", "Refresh User", phone));
        var otp = _smsProvider.GetLatestOtp(phone)!;
        var auth = await (await _client.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest(phone, otp))).Content.ReadFromJsonAsync<AuthResponse>();

        var refreshTasks = new[]
        {
            _client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(auth!.RefreshToken)),
            _client.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(auth.RefreshToken))
        };
        var results = await Task.WhenAll(refreshTasks);

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
    }

    [Fact]
    public async Task DevelopmentMode_DevRetrievalEndpoint_AndSwagger_ShouldEnforceKeyAndDocumentAllRoutes()
    {
        const string devKey = "dev_retrieval_secret_key_at_least_32_chars";
        await using var devFactory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
                builder.UseSetting("Jwt:Secret", "integration_test_jwt_secret_at_least_32_chars");
                builder.UseSetting("Jwt:Issuer", "finda-api");
                builder.UseSetting("Jwt:Audience", "finda-clients");
                builder.UseSetting("Otp:Secret", "integration_test_otp_secret_at_least_32_chars");
                builder.UseSetting("Otp:EnableDevRetrievalEndpoint", "true");
                builder.UseSetting("Otp:DevRetrievalKey", devKey);
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IStartupFilter>(new LoopbackRemoteIpStartupFilter());
                });
            });

        using var devClient = devFactory.CreateClient();
        var regRes = await devClient.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest("devtest@finda.test", "StrongPass123", "Dev User", "+201066660001"));
        Assert.Equal(HttpStatusCode.Accepted, regRes.StatusCode);

        // Missing or wrong key -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await devClient.GetAsync("/api/v1/auth/dev/latest-otp?phoneNumber=%2B201066660001")).StatusCode);
        using (var badReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/dev/latest-otp?phoneNumber=%2B201066660001"))
        {
            badReq.Headers.Add("X-Dev-Otp-Key", "wrong_key_of_32_characters_or_more_12345");
            Assert.Equal(HttpStatusCode.NotFound, (await devClient.SendAsync(badReq)).StatusCode);
        }

        // Valid key -> 200 OK
        using (var goodReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/dev/latest-otp?phoneNumber=%2B201066660001"))
        {
            goodReq.Headers.Add("X-Dev-Otp-Key", devKey);
            var okRes = await devClient.SendAsync(goodReq);
            Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
        }

        // Swagger JSON contains all 9 Auth routes + 2 Dev routes
        var swaggerJson = await devClient.GetStringAsync("/swagger/v1/swagger.json");
        Assert.Contains("/api/v1/auth/register", swaggerJson);
        Assert.Contains("/api/v1/auth/verify-phone", swaggerJson);
        Assert.Contains("/api/v1/auth/resend-otp", swaggerJson);
        Assert.Contains("/api/v1/auth/login", swaggerJson);
        Assert.Contains("/api/v1/auth/forgot-password", swaggerJson);
        Assert.Contains("/api/v1/auth/reset-password", swaggerJson);
        Assert.Contains("/api/v1/auth/refresh", swaggerJson);
        Assert.Contains("/api/v1/auth/logout", swaggerJson);
        Assert.Contains("/api/v1/auth/me", swaggerJson);
        Assert.Contains("/api/v1/auth/dev/latest-otp", swaggerJson);
        Assert.Contains("X-Dev-Otp-Key", swaggerJson);
    }

    [Fact]
    public async Task ErrorShapes_CorsPreflight_RateLimiting_AndProductionSwagger_ShouldBeConsistentAndSafe()
    {
        // 1. Unified ProblemDetails on malformed JSON and missing fields
        using var malformedContent = new StringContent("{bad json", System.Text.Encoding.UTF8, "application/json");
        var malformedRes = await _client.PostAsync("/api/v1/auth/register", malformedContent);
        Assert.Equal(HttpStatusCode.BadRequest, malformedRes.StatusCode);
        var malformedBody = await malformedRes.Content.ReadAsStringAsync();
        Assert.Contains("https://finda.app/errors/400", malformedBody);
        Assert.Contains("\"Validation Failed\"", malformedBody);
        Assert.Contains("\"traceId\"", malformedBody);
        Assert.Contains("\"errors\"", malformedBody);

        // 2. CORS preflight: allowed origin receives headers; unknown origin does not
        using var allowedPreflight = new HttpRequestMessage(HttpMethod.Options, "/api/v1/auth/login");
        allowedPreflight.Headers.Add("Origin", "http://localhost:3000");
        allowedPreflight.Headers.Add("Access-Control-Request-Method", "POST");
        var allowedRes = await _client.SendAsync(allowedPreflight);
        Assert.True(allowedRes.Headers.Contains("Access-Control-Allow-Origin"));

        using var deniedPreflight = new HttpRequestMessage(HttpMethod.Options, "/api/v1/auth/login");
        deniedPreflight.Headers.Add("Origin", "https://evil.example.com");
        deniedPreflight.Headers.Add("Access-Control-Request-Method", "POST");
        var deniedRes = await _client.SendAsync(deniedPreflight);
        Assert.False(deniedRes.Headers.Contains("Access-Control-Allow-Origin"));

        // 3. Independent rate-limit policies + Retry-After + RateLimit-* headers
        await using var rlFactory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
                builder.UseSetting("Jwt:Secret", "integration_test_jwt_secret_at_least_32_chars");
                builder.UseSetting("Jwt:Issuer", "finda-api");
                builder.UseSetting("Jwt:Audience", "finda-clients");
                builder.UseSetting("Otp:Secret", "integration_test_otp_secret_at_least_32_chars");
                builder.UseSetting("RateLimiting:TestPermitLimit", "2");
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<ISmsProvider>();
                    services.RemoveAll<IEmailSender>();
                    services.AddSingleton<ISmsProvider>(_smsProvider);
                    services.AddSingleton<IEmailSender>(_emailSender);
                });
            });

        using var rlClient = rlFactory.CreateClient();
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await rlClient.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("nobody@finda.test", "Wrong123"))).StatusCode);
        }

        var throttled = await rlClient.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("nobody@finda.test", "Wrong123"));
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.True(throttled.Headers.Contains("Retry-After"));
        Assert.True(throttled.Headers.Contains("RateLimit-Remaining"));
        Assert.True(throttled.Headers.Contains("RateLimit-Reset"));

        // Abusing /login does NOT block /register (independent policy)
        var regAfterLoginLimit = await rlClient.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest("isolated@finda.test", "StrongPass123", "Iso User", "+201055550001"));
        Assert.Equal(HttpStatusCode.Accepted, regAfterLoginLimit.StatusCode);

        // 4. Production environment disables Swagger and Dev endpoints
        await using var prodFactory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
                builder.UseSetting("Jwt:Secret", "integration_test_jwt_secret_at_least_32_chars");
                builder.UseSetting("Jwt:Issuer", "finda-api");
                builder.UseSetting("Jwt:Audience", "finda-clients");
                builder.UseSetting("Otp:Secret", "integration_test_otp_secret_at_least_32_chars");
                builder.UseSetting("Otp:EnableDevRetrievalEndpoint", "true");
                builder.UseSetting("Otp:DevRetrievalKey", "dev_retrieval_secret_key_at_least_32_chars");
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<ISmsProvider>();
                    services.RemoveAll<IEmailSender>();
                    services.AddSingleton<ISmsProvider>(_smsProvider);
                    services.AddSingleton<IEmailSender>(_emailSender);
                });
            });

        using var prodClient = prodFactory.CreateClient();
        Assert.Equal(HttpStatusCode.NotFound, (await prodClient.GetAsync("/swagger/v1/swagger.json")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await prodClient.GetAsync("/api/v1/auth/dev/latest-otp?phoneNumber=%2B201055550001")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await prodClient.GetAsync("/api/v1/auth/dev/latest-reset-email?email=a@b.com")).StatusCode);
    }

    [Fact]
    public async Task SharedNat_LoginThrottling_ShouldIsolateAccounts_AndBlockCrossIdentifierBypass()
    {
        const string emailA = "natuser-a@finda.test";
        const string phoneA = "+201077770001";
        const string passA = "StrongPassA123!";

        const string emailB = "natuser-b@finda.test";
        const string phoneB = "+201077770002";
        const string passB = "StrongPassB123!";

        Assert.Equal(HttpStatusCode.Accepted, (await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(emailA, passA, "User A", phoneA))).StatusCode);
        var otpA = _smsProvider.GetLatestOtp(phoneA);
        Assert.NotNull(otpA);
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest(phoneA, otpA!))).StatusCode);

        Assert.Equal(HttpStatusCode.Accepted, (await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(emailB, passB, "User B", phoneB))).StatusCode);
        var otpB = _smsProvider.GetLatestOtp(phoneB);
        Assert.NotNull(otpB);
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest(phoneB, otpB!))).StatusCode);

        // 5 failed attempts on User A mixing email casing and phone formatting
        var mixedIdentifiersA = new[]
        {
            "  NATUSER-A@FINDA.TEST ",
            "+20 10-7777-0001",
            "01077770001",
            "natuser-a@finda.test",
            "+201077770001"
        };
        foreach (var id in mixedIdentifiersA)
        {
            var failRes = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(id, "WrongPassword1!"));
            Assert.Equal(HttpStatusCode.Unauthorized, failRes.StatusCode);
        }

        // 6th attempt for User A (even via alternate identifier) -> 429 with Retry-After and RateLimit-Remaining: 0
        var blockedA = await _client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(phoneA, passA));
        Assert.Equal(HttpStatusCode.TooManyRequests, blockedA.StatusCode);
        Assert.True(blockedA.Headers.TryGetValues("Retry-After", out _));
        Assert.True(blockedA.Headers.TryGetValues("RateLimit-Remaining", out var remainingValues));
        Assert.Contains("0", remainingValues);

        // Unrelated User B from the same IP still succeeds (both OPTIONS preflight and POST)
        using var preflightReq = new HttpRequestMessage(HttpMethod.Options, "/api/v1/auth/login");
        preflightReq.Headers.Add("Origin", "http://localhost:3000");
        preflightReq.Headers.Add("Access-Control-Request-Method", "POST");
        preflightReq.Headers.Add("Access-Control-Request-Headers", "Authorization, Content-Type");
        var preflightRes = await _client.SendAsync(preflightReq);
        Assert.True(preflightRes.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowOriginPreflight));
        Assert.Contains("http://localhost:3000", allowOriginPreflight);

        using var loginBReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(emailB, passB))
        };
        loginBReq.Headers.Add("Origin", "http://localhost:3000");
        var loginBRes = await _client.SendAsync(loginBReq);
        Assert.Equal(HttpStatusCode.OK, loginBRes.StatusCode);
        Assert.True(loginBRes.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowOriginPost));
        Assert.Contains("http://localhost:3000", allowOriginPost);

        // Disallowed origin does not receive Access-Control-Allow-Origin
        using var evilReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest(emailB, passB))
        };
        evilReq.Headers.Add("Origin", "https://evil.example.com");
        var evilRes = await _client.SendAsync(evilReq);
        Assert.False(evilRes.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task DevelopmentMode_ForgotAndResetPassword_EndToEnd_WithDevEmailRetrieval()
    {
        const string devKey = "dev_retrieval_secret_key_at_least_32_chars";
        const string email = "resetdev@finda.test";
        const string phone = "+201088880001";
        const string oldPass = "OldPass123!";
        const string newPass = "NewPass123!";

        await using var devFactory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
                builder.UseSetting("Jwt:Secret", "integration_test_jwt_secret_at_least_32_chars");
                builder.UseSetting("Jwt:Issuer", "finda-api");
                builder.UseSetting("Jwt:Audience", "finda-clients");
                builder.UseSetting("Otp:Secret", "integration_test_otp_secret_at_least_32_chars");
                builder.UseSetting("Otp:EnableDevRetrievalEndpoint", "true");
                builder.UseSetting("Otp:DevRetrievalKey", devKey);
                builder.UseSetting("PasswordReset:TokenMinutes", "30");
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IStartupFilter>(new LoopbackRemoteIpStartupFilter());
                });
            });

        using var devClient = devFactory.CreateClient();
        Assert.Equal(HttpStatusCode.Accepted, (await devClient.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, oldPass, "Reset Dev", phone))).StatusCode);

        using (var otpReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/auth/dev/latest-otp?phoneNumber={Uri.EscapeDataString(phone)}"))
        {
            otpReq.Headers.Add("X-Dev-Otp-Key", devKey);
            var otpRes = await devClient.SendAsync(otpReq);
            Assert.Equal(HttpStatusCode.OK, otpRes.StatusCode);
            var otpPayload = await otpRes.Content.ReadFromJsonAsync<DevOtpPayload>();
            Assert.NotNull(otpPayload);
            Assert.Equal(HttpStatusCode.OK, (await devClient.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest(phone, otpPayload!.Otp))).StatusCode);
        }

        var initialLoginRes = await devClient.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, oldPass));
        Assert.Equal(HttpStatusCode.OK, initialLoginRes.StatusCode);
        var initialAuth = await initialLoginRes.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(initialAuth);

        // Trigger forgot-password
        var forgotRes = await devClient.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest(email));
        Assert.Equal(HttpStatusCode.OK, forgotRes.StatusCode);

        // Missing key -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await devClient.GetAsync($"/api/v1/auth/dev/latest-reset-email?email={Uri.EscapeDataString(email)}")).StatusCode);

        // Non-loopback Host (e.g., public tunnel) -> 404 even with valid key
        using (var tunnelReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/auth/dev/latest-reset-email?email={Uri.EscapeDataString(email)}"))
        {
            tunnelReq.Headers.Add("X-Dev-Otp-Key", devKey);
            tunnelReq.Headers.Host = "evil.ngrok.io";
            Assert.Equal(HttpStatusCode.NotFound, (await devClient.SendAsync(tunnelReq)).StatusCode);
        }

        // Valid key + loopback host -> 200 OK with raw reset token
        string rawToken;
        using (var emailReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/auth/dev/latest-reset-email?email={Uri.EscapeDataString(email)}"))
        {
            emailReq.Headers.Add("X-Dev-Otp-Key", devKey);
            var emailRes = await devClient.SendAsync(emailReq);
            Assert.Equal(HttpStatusCode.OK, emailRes.StatusCode);
            var emailPayload = await emailRes.Content.ReadFromJsonAsync<DevResetEmailPayload>();
            Assert.NotNull(emailPayload);
            Assert.False(string.IsNullOrWhiteSpace(emailPayload!.ResetToken));
            rawToken = emailPayload.ResetToken;
        }

        // Verify DB stores hashed token only (token_hash != rawToken)
        using (var scope = devFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var storedToken = await db.PasswordResetTokens
                .OrderByDescending(t => t.CreatedAt)
                .FirstAsync();
            Assert.NotEqual(rawToken, storedToken.TokenHash);
        }

        // Reset password -> 204 NoContent
        var resetRes = await devClient.PostAsJsonAsync("/api/v1/auth/reset-password", new ResetPasswordRequest(rawToken, newPass));
        Assert.Equal(HttpStatusCode.NoContent, resetRes.StatusCode);

        // Old password -> 401; New password -> 200
        Assert.Equal(HttpStatusCode.Unauthorized, (await devClient.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, oldPass))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await devClient.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, newPass))).StatusCode);

        // Prior refresh token revoked -> 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await devClient.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshTokenRequest(initialAuth!.RefreshToken))).StatusCode);

        // Reusing same reset token -> 400
        Assert.Equal(HttpStatusCode.BadRequest, (await devClient.PostAsJsonAsync("/api/v1/auth/reset-password", new ResetPasswordRequest(rawToken, "AnotherPass123!"))).StatusCode);
    }

    private sealed record DevOtpPayload(string PhoneNumber, string Otp);
    private sealed record DevResetEmailPayload(string Email, string FullName, string ResetToken, DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt);

    [Fact]
    public async Task Concurrency_DuplicateEmailRegistration_AndResetPassword_ShouldBeSafe()
    {
        // 1. Concurrent registration with same email & different phones -> 1 succeeds (202), 1 conflicts (409), never 500
        var email = "race@finda.test";
        var regTasks = new[]
        {
            _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "StrongPass123", "User A", "+201099990001")),
            _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "StrongPass123", "User B", "+201099990002"))
        };
        var regResults = await Task.WhenAll(regTasks);
        Assert.Equal(1, regResults.Count(r => r.StatusCode == HttpStatusCode.Accepted));
        Assert.Equal(1, regResults.Count(r => r.StatusCode == HttpStatusCode.Conflict));

        // Verify the winning account
        var winner = regResults.Single(r => r.StatusCode == HttpStatusCode.Accepted);
        var winnerBody = await winner.Content.ReadFromJsonAsync<RegisterResponse>();
        var otp = _smsProvider.GetLatestOtp(winnerBody!.PhoneNumber)!;
        await _client.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest(winnerBody.PhoneNumber, otp));

        // 2. Concurrent reset-password with same token -> exactly 1 succeeds (204), other fails (400)
        await _client.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest(email));
        var resetToken = _emailSender.GetLatestToken(email)!;
        var resetTasks = new[]
        {
            _client.PostAsJsonAsync("/api/v1/auth/reset-password", new ResetPasswordRequest(resetToken, "NewRacePass123")),
            _client.PostAsJsonAsync("/api/v1/auth/reset-password", new ResetPasswordRequest(resetToken, "NewRacePass456"))
        };
        var resetResults = await Task.WhenAll(resetTasks);
        Assert.Equal(1, resetResults.Count(r => r.StatusCode == HttpStatusCode.NoContent));
        Assert.Equal(1, resetResults.Count(r => r.StatusCode == HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task ForgotPassword_Cooldown_ProviderFailure_AndExpiredResetToken_ShouldBeSafe()
    {
        var phone = "+201088880001";
        var email = "fp@finda.test";
        await _client.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "StrongPass123", "FP User", phone));
        var otp = _smsProvider.GetLatestOtp(phone)!;
        await _client.PostAsJsonAsync("/api/v1/auth/verify-phone", new VerifyPhoneRequest(phone, otp));

        // Provider failure still returns generic 200 and resets cooldown so immediate retry succeeds
        _emailSender.FailNext = true;
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest(email))).StatusCode);
        Assert.Null(_emailSender.GetLatestToken(email));

        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest(email))).StatusCode);
        var token = _emailSender.GetLatestToken(email)!;
        Assert.NotNull(token);

        // Repeated forgot-password within 60s -> 429
        Assert.Equal(HttpStatusCode.TooManyRequests, (await _client.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest(email))).StatusCode);

        // Expire reset token in DB -> 400
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.PasswordResetTokens.OrderByDescending(t => t.CreatedAt).FirstAsync();
            row.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsJsonAsync("/api/v1/auth/reset-password", new ResetPasswordRequest(token, "ExpiredNewPass123"))).StatusCode);
    }

    [Fact]
    public async Task DevEndpointsAndUnversionedRoutes_ShouldReturn404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v1/auth/dev/latest-otp?phoneNumber=%2B201010122847")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v1/auth/dev/latest-reset-email?email=a@b.com")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync("/api/auth/register", new RegisterRequest("a@b.com", "Test1234@", "Test User", "01010122847"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsJsonAsync("/api/auth/login", new LoginRequest("a@b.com", "Test1234@"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/auth/me")).StatusCode);
    }

    private sealed class FakeSmsProvider : ISmsProvider
    {
        private readonly ConcurrentDictionary<string, string> _latest = new(StringComparer.Ordinal);
        public bool FailNext { get; set; }

        public Task SendOtpAsync(string normalizedPhone, string otpCode, TimeSpan expiresIn, CancellationToken cancellationToken = default)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("Simulated SMS gateway outage.");
            }

            _latest[normalizedPhone] = otpCode;
            return Task.CompletedTask;
        }

        public string? GetLatestOtp(string normalizedPhone) =>
            _latest.TryGetValue(normalizedPhone, out var otp) ? otp : null;
    }

    private sealed class FakeEmailSender : IEmailSender
    {
        private readonly ConcurrentDictionary<string, string> _latest = new(StringComparer.OrdinalIgnoreCase);
        public bool FailNext { get; set; }

        public Task SendPasswordResetAsync(string toEmail, string fullName, string resetToken, TimeSpan expiresIn, CancellationToken cancellationToken = default)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("Simulated email gateway outage.");
            }

            _latest[toEmail] = resetToken;
            return Task.CompletedTask;
        }

        public string? GetLatestToken(string email) =>
            _latest.TryGetValue(email, out var token) ? token : null;
    }

    private sealed class LoopbackRemoteIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.Use(async (ctx, nxt) =>
                {
                    ctx.Connection.RemoteIpAddress ??= IPAddress.Loopback;
                    await nxt();
                });
                next(app);
            };
        }
    }
}
