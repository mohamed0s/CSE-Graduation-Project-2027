using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Backend.Api.Middleware;
using Backend.Api.Services;
using Backend.Api.Swagger;
using Backend.Application;
using Backend.Application.Auth;
using Backend.Application.Common.Interfaces;
using Backend.Application.Locations;
using Backend.Infrastructure;
using Backend.Infrastructure.Identity;
using Backend.Infrastructure.Options;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Npgsql;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, services, configuration) =>
{
    configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console();
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();

builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration, builder.Environment.IsDevelopment());

builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            var errors = context.ModelState
                .Where(kvp => kvp.Value?.Errors.Count > 0)
                .ToDictionary(
                    kvp => NormalizeModelStateKey(kvp.Key),
                    kvp => kvp.Value!.Errors
                        .Select(e => string.IsNullOrWhiteSpace(e.ErrorMessage) ? "Invalid value." : e.ErrorMessage)
                        .ToArray());

            var problem = new HttpValidationProblemDetails(errors)
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Validation Failed",
                Detail = "One or more validation errors occurred.",
                Instance = context.HttpContext.Request.Path,
                Type = "https://finda.app/errors/400"
            };
            problem.Extensions["traceId"] = context.HttpContext.TraceIdentifier;

            return new BadRequestObjectResult(problem)
            {
                ContentTypes = { "application/problem+json" }
            };
        };
    });
builder.Services.AddProblemDetails();
builder.Services.AddResponseCaching();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Never trust arbitrary X-Forwarded-For headers; only trust explicitly configured proxies/networks.
    var knownProxies = builder.Configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [];
    foreach (var proxy in knownProxies)
    {
        if (IPAddress.TryParse(proxy, out var ip))
        {
            options.KnownProxies.Add(ip);
        }
    }

    var knownNetworks = builder.Configuration.GetSection("ReverseProxy:KnownNetworks").Get<string[]>() ?? [];
    foreach (var cidr in knownNetworks)
    {
        var parts = cidr.Split('/', 2);
        if (parts.Length == 2 && IPAddress.TryParse(parts[0], out var prefix) && int.TryParse(parts[1], out var prefixLen))
        {
            options.KnownIPNetworks.Add(new System.Net.IPNetwork(prefix, prefixLen));
        }
    }
});

// Note: Built-in fixed-window RateLimiter and InMemoryAuthCooldownStore are per-instance.
// Multi-instance deployments require a distributed store (e.g., Redis) for shared counters.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        var retryAfterSeconds = 300;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        }

        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString();
        context.HttpContext.Response.Headers["RateLimit-Remaining"] = "0";
        context.HttpContext.Response.Headers["RateLimit-Reset"] = retryAfterSeconds.ToString();

        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Too Many Requests",
            Detail = "Rate limit exceeded. Please try again later.",
            Instance = context.HttpContext.Request.Path,
            Type = "https://finda.app/errors/429"
        };
        problem.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
        problem.Extensions["errorCode"] = "RATE_LIMIT_EXCEEDED";
        problem.Extensions["retryAfterSeconds"] = retryAfterSeconds;

        await context.HttpContext.Response.WriteAsJsonAsync(
            problem,
            options: null,
            contentType: "application/problem+json",
            cancellationToken);
    };

    var isTesting = builder.Environment.IsEnvironment("Testing");
    var overrideLimit = builder.Configuration.GetValue<int?>("RateLimiting:TestPermitLimit");
    var windowMinutes = builder.Configuration.GetValue<int?>("RateLimiting:WindowMinutes") ?? 5;
    var window = TimeSpan.FromMinutes(windowMinutes);

    int ResolveLimit(int defaultLimit) => isTesting ? (overrideLimit ?? 1000) : defaultLimit;

    void AddIpPolicy(string policyName, int defaultLimit)
    {
        var limit = ResolveLimit(defaultLimit);
        options.AddPolicy(policyName, httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                $"{policyName}:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = limit,
                    Window = window,
                    QueueLimit = 0,
                    AutoReplenishment = true
                }));
    }

    AddIpPolicy("RegisterPolicy", 10);
    AddIpPolicy("VerifyPhonePolicy", 15);
    AddIpPolicy("ResendOtpPolicy", 10);
    // Higher IP threshold for LoginPolicy so shared NATs (universities, offices, mobile carriers)
    // do not lock out unrelated users when one account triggers account-level failure throttling.
    AddIpPolicy("LoginPolicy", builder.Configuration.GetValue<int?>("RateLimiting:LoginIpPermitLimit") ?? 100);
    AddIpPolicy("ForgotPasswordPolicy", 10);
    AddIpPolicy("ResetPasswordPolicy", 10);
    AddIpPolicy("RefreshPolicy", 30);
});

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? new[] { "http://localhost:3000" };
var allowCredentials = builder.Configuration.GetValue<bool>("Cors:AllowCredentials");

builder.Services.AddCors(options =>
{
    options.AddPolicy("DefaultCors", policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "OPTIONS")
            .WithHeaders("Authorization", "Content-Type", "X-Correlation-Id", "X-Dev-Otp-Key");

        if (allowCredentials)
        {
            policy.AllowCredentials();
        }
    });
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "FINDA Backend API",
        Version = "v1",
        Description = "FINDA Backend REST API. Authentication uses Bearer JWT access tokens (15m) and rotating refresh tokens (14d), with Phone OTP account activation and Email password recovery."
    });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter your JWT access token."
    });
    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });

    var apiXml = Path.Combine(AppContext.BaseDirectory, $"{typeof(Program).Assembly.GetName().Name}.xml");
    if (File.Exists(apiXml))
    {
        options.IncludeXmlComments(apiXml);
    }

    var appXml = Path.Combine(AppContext.BaseDirectory, $"{typeof(IAuthService).Assembly.GetName().Name}.xml");
    if (File.Exists(appXml))
    {
        options.IncludeXmlComments(appXml);
    }

    options.SchemaFilter<AuthSwaggerSchemaFilter>();
    options.SchemaFilter<LocationsSwaggerSchemaFilter>();
    options.OperationFilter<AuthSwaggerOperationFilter>();
});

var app = builder.Build();

if (args.Contains("--seed-locations", StringComparer.OrdinalIgnoreCase))
{
    if (!app.Environment.IsDevelopment())
    {
        throw new InvalidOperationException("The '--seed-locations' command is restricted to Development environment.");
    }

    using var seedScope = app.Services.CreateScope();
    var importer = seedScope.ServiceProvider.GetRequiredService<IAdministrativeLocationImporter>();
    var result = await importer.ImportFromFileAsync();
    Log.Information(
        "Administrative locations seeded: Total={TotalRead}, Inserted={Inserted}, Updated={Updated}, Unchanged={Unchanged}, SkippedManual={SkippedManuallyManaged}",
        result.TotalRead,
        result.Inserted,
        result.Updated,
        result.Unchanged,
        result.SkippedManuallyManaged);
    return;
}

if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
{
    var smsProvider = app.Services.GetRequiredService<ISmsProvider>();
    var emailSender = app.Services.GetRequiredService<IEmailSender>();
    if (smsProvider is UnconfiguredSmsProvider || emailSender is UnconfiguredEmailSender)
    {
        throw new InvalidOperationException(
            "Production/Staging environments require configured ISmsProvider and IEmailSender implementations.");
    }
}

var rawCs = app.Configuration.GetConnectionString("Default");
if (!string.IsNullOrWhiteSpace(rawCs))
{
    var csb = new NpgsqlConnectionStringBuilder(rawCs);
    Log.Information(
        "Database target configured: Host={DbHost}, Port={DbPort}, Database={DbName}, Username={DbUser}",
        csb.Host, csb.Port, csb.Database, csb.Username);
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseHsts();
}

app.UseForwardedHeaders();
app.UseCors("DefaultCors");
app.UseResponseCaching();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health").AllowAnonymous();
app.MapControllers();

var otpSettings = app.Services.GetRequiredService<IOptions<OtpOptions>>().Value;
if (app.Environment.IsDevelopment() && otpSettings.EnableDevRetrievalEndpoint)
{
    app.MapGet("/api/v1/auth/dev/latest-otp", (
        HttpContext httpContext,
        string phoneNumber,
        IPhoneNumberNormalizer normalizer,
        IDevOtpStore devOtpStore,
        IOptions<OtpOptions> opts) =>
    {
        if (!IsAuthorizedDevRetrieval(httpContext, opts.Value))
        {
            return Results.NotFound();
        }

        if (!normalizer.TryNormalize(phoneNumber, out var normalized))
        {
            return Results.BadRequest(new { error = "Invalid phone number." });
        }

        return devOtpStore.TryGetLatest(normalized, out var entry) && entry is not null
            ? Results.Ok(entry)
            : Results.NotFound();
    })
    .AllowAnonymous()
    .WithTags("Auth (Development Only)")
    .WithSummary("Retrieve latest in-memory OTP for local Development testing only.")
    .WithDescription("Development-only & disabled by default (`Otp:EnableDevRetrievalEndpoint=true`). Loopback-only and requires `X-Dev-Otp-Key` header. Never available in Staging or Production.")
    .Produces<DevOtpEntry>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status400BadRequest)
    .Produces(StatusCodes.Status404NotFound);

    app.MapGet("/api/v1/auth/dev/latest-reset-email", (
        HttpContext httpContext,
        string email,
        IDevEmailStore devEmailStore,
        IOptions<OtpOptions> opts) =>
    {
        if (!IsAuthorizedDevRetrieval(httpContext, opts.Value))
        {
            return Results.NotFound();
        }

        var normalizedEmail = email.Trim().ToLowerInvariant();
        return devEmailStore.TryGetLatest(normalizedEmail, out var entry) && entry is not null
            ? Results.Ok(entry)
            : Results.NotFound();
    })
    .AllowAnonymous()
    .WithTags("Auth (Development Only)")
    .WithSummary("Retrieve latest in-memory password reset email token for local Development testing only.")
    .WithDescription("Development-only & disabled by default (`Otp:EnableDevRetrievalEndpoint=true`). Loopback-only and requires `X-Dev-Otp-Key` header. Never available in Staging or Production.")
    .Produces<DevEmailEntry>(StatusCodes.Status200OK)
    .Produces(StatusCodes.Status404NotFound);
}

app.Run();

static string NormalizeModelStateKey(string rawKey)
{
    if (string.IsNullOrWhiteSpace(rawKey))
    {
        return "body";
    }

    var trimmed = rawKey.StartsWith("$.", StringComparison.Ordinal) ? rawKey[2..] : rawKey;
    var lastSegment = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? trimmed;
    return JsonNamingPolicy.CamelCase.ConvertName(lastSegment);
}

static bool IsAuthorizedDevRetrieval(HttpContext context, OtpOptions options)
{
    var remoteIp = context.Connection.RemoteIpAddress;
    if (remoteIp is null || !IPAddress.IsLoopback(remoteIp))
    {
        return false;
    }

    var requestHost = context.Request.Host.Host;
    if (!string.Equals(requestHost, "localhost", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(requestHost, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(requestHost, "::1", StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    // Reject requests routed through public reverse tunnels.
    if (context.Request.Headers.TryGetValue("X-Forwarded-Host", out var forwardedHost))
    {
        var host = forwardedHost.ToString();
        if (!host.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) &&
            !host.StartsWith("127.0.0.1", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
    }

    if (!context.Request.Headers.TryGetValue("X-Dev-Otp-Key", out var providedKey))
    {
        return false;
    }

    var expectedBytes = Encoding.UTF8.GetBytes(options.DevRetrievalKey);
    var providedBytes = Encoding.UTF8.GetBytes(providedKey.ToString());
    return expectedBytes.Length >= 32 &&
           expectedBytes.Length == providedBytes.Length &&
           CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
}

public partial class Program;
