using FluentValidation;

namespace Backend.Application.Auth;

internal static class PasswordValidationRules
{
    public static IRuleBuilderOptions<T, string> ApplyPasswordPolicy<T>(this IRuleBuilder<T, string> ruleBuilder)
    {
        return ruleBuilder
            .NotEmpty()
            .MinimumLength(8)
            .MaximumLength(128)
            .Matches("[A-Z]").WithMessage("Password must contain at least one uppercase letter.")
            .Matches("[a-z]").WithMessage("Password must contain at least one lowercase letter.")
            .Matches("[0-9]").WithMessage("Password must contain at least one digit.");
    }
}

public sealed class RegisterRequestValidator : AbstractValidator<RegisterRequest>
{
    public RegisterRequestValidator(IPhoneNumberNormalizer phoneNormalizer)
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(255);

        RuleFor(x => x.Password).ApplyPasswordPolicy();

        RuleFor(x => x.FullName)
            .NotEmpty()
            .MinimumLength(2)
            .MaximumLength(150);

        RuleFor(x => x.PhoneNumber)
            .NotEmpty()
            .MaximumLength(30)
            .Must(p => phoneNormalizer.TryNormalize(p, out _))
            .WithMessage("PhoneNumber must be a valid Egyptian mobile number or E.164 international number.");
    }
}

public sealed class VerifyPhoneRequestValidator : AbstractValidator<VerifyPhoneRequest>
{
    public VerifyPhoneRequestValidator(IPhoneNumberNormalizer phoneNormalizer)
    {
        RuleFor(x => x.PhoneNumber)
            .NotEmpty()
            .Must(p => phoneNormalizer.TryNormalize(p, out _))
            .WithMessage("PhoneNumber must be a valid Egyptian mobile number or E.164 international number.");

        RuleFor(x => x.Otp)
            .NotEmpty()
            .Matches("^[0-9]{6}$")
            .WithMessage("Otp must be a 6-digit numeric code.");
    }
}

public sealed class ResendOtpRequestValidator : AbstractValidator<ResendOtpRequest>
{
    public ResendOtpRequestValidator(IPhoneNumberNormalizer phoneNormalizer)
    {
        RuleFor(x => x.PhoneNumber)
            .NotEmpty()
            .Must(p => phoneNormalizer.TryNormalize(p, out _))
            .WithMessage("PhoneNumber must be a valid Egyptian mobile number or E.164 international number.");
    }
}

public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator(IPhoneNumberNormalizer phoneNormalizer)
    {
        RuleFor(x => x.Identifier)
            .NotEmpty()
            .MaximumLength(255)
            .Must((id) => IsValidIdentifier(id, phoneNormalizer))
            .WithMessage("Identifier must be a valid email address or phone number.");

        RuleFor(x => x.Password).NotEmpty();
    }

    private static bool IsValidIdentifier(string? identifier, IPhoneNumberNormalizer phoneNormalizer)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            return false;
        }

        var trimmed = identifier.Trim();
        if (trimmed.Contains('@'))
        {
            return trimmed.Length <= 255 && System.Net.Mail.MailAddress.TryCreate(trimmed, out _);
        }

        return phoneNormalizer.TryNormalize(trimmed, out _);
    }
}

public sealed class ForgotPasswordRequestValidator : AbstractValidator<ForgotPasswordRequest>
{
    public ForgotPasswordRequestValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(255);
    }
}

public sealed class ResetPasswordRequestValidator : AbstractValidator<ResetPasswordRequest>
{
    public ResetPasswordRequestValidator()
    {
        RuleFor(x => x.Token).NotEmpty();
        RuleFor(x => x.NewPassword).ApplyPasswordPolicy();
    }
}

public sealed class RefreshTokenRequestValidator : AbstractValidator<RefreshTokenRequest>
{
    public RefreshTokenRequestValidator()
    {
        RuleFor(x => x.RefreshToken).NotEmpty();
    }
}

public sealed class LogoutRequestValidator : AbstractValidator<LogoutRequest>
{
    public LogoutRequestValidator()
    {
        RuleFor(x => x.RefreshToken).NotEmpty();
    }
}
