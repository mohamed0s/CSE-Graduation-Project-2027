using System.ComponentModel.DataAnnotations;

namespace Backend.Infrastructure.Options;

public sealed class OtpOptions
{
    public const string SectionName = "Otp";

    public string Secret { get; set; } = string.Empty;

    [Range(4, 10)]
    public int CodeLength { get; set; } = 6;

    [Range(1, 60)]
    public int ExpiryMinutes { get; set; } = 5;

    [Range(10, 600)]
    public int ResendCooldownSeconds { get; set; } = 60;

    [Range(1, 10)]
    public int MaxAttempts { get; set; } = 5;

    [Range(1, 50)]
    public int MaxResendsPerHour { get; set; } = 5;

    public bool EnableDevRetrievalEndpoint { get; set; } = false;

    public string DevRetrievalKey { get; set; } = string.Empty;
}

public sealed class PasswordResetOptions
{
    public const string SectionName = "PasswordReset";

    [Range(5, 1440)]
    public int TokenMinutes { get; set; } = 30;
}
