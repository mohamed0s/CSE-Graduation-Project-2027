using System.Security.Cryptography;
using System.Text;
using Backend.Application.Auth;
using Backend.Application.Common.Interfaces;
using Backend.Application.Locations;
using Backend.Infrastructure.Data;
using Backend.Infrastructure.Identity;
using Backend.Infrastructure.Options;
using Backend.Infrastructure.Persistence;
using Backend.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Backend.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        bool isDevelopment)
    {
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddSingleton<IPasswordHashingService, PasswordHashingService>();
        services.AddScoped<ITokenService, JwtTokenService>();

        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            var hint = isDevelopment
                ? " Configure it via User Secrets: dotnet user-secrets set \"ConnectionStrings:Default\" \"Host=localhost;Port=5432;Database=finda_dev;Username=finda;Password=<password>\" --project src/Backend.Api"
                : string.Empty;
            throw new InvalidOperationException($"Required configuration 'ConnectionStrings:Default' is missing.{hint}");
        }

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.UseNetTopologySuite()));

        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        services.AddOptions<AdministrativeLocationImportOptions>()
            .Bind(configuration.GetSection(AdministrativeLocationImportOptions.SectionName));
        services.AddScoped<IAdministrativeLocationImporter, AdministrativeLocationImporter>();

        var jwtOptionsBuilder = services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName));

        if (!isDevelopment)
        {
            jwtOptionsBuilder.ValidateDataAnnotations().ValidateOnStart();
        }

        var jwtOptions = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
        var hasValidSecret = !string.IsNullOrWhiteSpace(jwtOptions.Secret) && jwtOptions.Secret.Length >= 32;
        if (!hasValidSecret && !isDevelopment)
        {
            throw new InvalidOperationException("Required configuration 'Jwt:Secret' must be at least 32 characters in non-Development environments.");
        }

        services.AddOptions<PasswordResetOptions>()
            .Bind(configuration.GetSection(PasswordResetOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        var otpOptions = configuration.GetSection(OtpOptions.SectionName).Get<OtpOptions>() ?? new OtpOptions();
        var hasValidOtpSecret = !string.IsNullOrWhiteSpace(otpOptions.Secret) && otpOptions.Secret.Length >= 32;
        if (!hasValidOtpSecret && !isDevelopment)
        {
            throw new InvalidOperationException("Required configuration 'Otp:Secret' must be at least 32 characters in non-Development environments.");
        }

        if (isDevelopment && otpOptions.EnableDevRetrievalEndpoint &&
            (string.IsNullOrWhiteSpace(otpOptions.DevRetrievalKey) || otpOptions.DevRetrievalKey.Length < 32))
        {
            throw new InvalidOperationException("When 'Otp:EnableDevRetrievalEndpoint' is true in Development, 'Otp:DevRetrievalKey' must be at least 32 characters.");
        }

        var devFallbackOtpSecret = hasValidOtpSecret
            ? otpOptions.Secret
            : Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        services.AddOptions<OtpOptions>()
            .Bind(configuration.GetSection(OtpOptions.SectionName))
            .PostConfigure(opts =>
            {
                if (isDevelopment && (string.IsNullOrWhiteSpace(opts.Secret) || opts.Secret.Length < 32))
                {
                    opts.Secret = devFallbackOtpSecret;
                }
            })
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton<IOtpService, HmacOtpService>();
        services.AddSingleton<IAuthCooldownStore, InMemoryAuthCooldownStore>();

        if (isDevelopment)
        {
            services.AddSingleton<IDevOtpStore, InMemoryDevOtpStore>();
            services.AddSingleton<ISmsProvider, DevSmsProvider>();
            services.AddSingleton<IDevEmailStore, InMemoryDevEmailStore>();
            services.AddSingleton<IEmailSender, DevEmailSender>();
        }
        else
        {
            services.AddSingleton<ISmsProvider, UnconfiguredSmsProvider>();
            services.AddSingleton<IEmailSender, UnconfiguredEmailSender>();
        }

        services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                if (hasValidSecret)
                {
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = true,
                        ValidIssuer = jwtOptions.Issuer,
                        ValidateAudience = true,
                        ValidAudience = jwtOptions.Audience,
                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.FromSeconds(30),
                        ValidateIssuerSigningKey = true,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Secret))
                    };
                }
            });

        services.AddAuthorization();

        var healthChecks = services.AddHealthChecks();
        if (!string.IsNullOrWhiteSpace(configuration.GetConnectionString("Default")))
        {
            healthChecks.AddDbContextCheck<AppDbContext>("postgres");
        }

        return services;
    }
}
