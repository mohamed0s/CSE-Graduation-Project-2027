using System.Text.RegularExpressions;

namespace Backend.Application.Auth;

public sealed partial class PhoneNumberNormalizer : IPhoneNumberNormalizer
{
    [GeneratedRegex(@"[\s\-\(\)]", RegexOptions.Compiled)]
    private static partial Regex StripFormattingRegex();

    [GeneratedRegex(@"^01[0125][0-9]{8}$", RegexOptions.Compiled)]
    private static partial Regex EgyptLocalRegex();

    [GeneratedRegex(@"^201[0125][0-9]{8}$", RegexOptions.Compiled)]
    private static partial Regex EgyptWithoutPlusRegex();

    [GeneratedRegex(@"^\+[1-9][0-9]{7,14}$", RegexOptions.Compiled)]
    private static partial Regex E164Regex();

    public bool TryNormalize(string? rawPhoneNumber, out string normalizedE164)
    {
        normalizedE164 = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPhoneNumber))
        {
            return false;
        }

        var cleaned = StripFormattingRegex().Replace(rawPhoneNumber.Trim(), string.Empty);

        if (EgyptLocalRegex().IsMatch(cleaned))
        {
            normalizedE164 = $"+20{cleaned[1..]}";
            return true;
        }

        if (EgyptWithoutPlusRegex().IsMatch(cleaned))
        {
            normalizedE164 = $"+{cleaned}";
            return true;
        }

        if (E164Regex().IsMatch(cleaned))
        {
            normalizedE164 = cleaned;
            return true;
        }

        return false;
    }

    public string NormalizeOrThrow(string rawPhoneNumber)
    {
        if (!TryNormalize(rawPhoneNumber, out var normalized))
        {
            throw new ArgumentException("Invalid phone number format.", nameof(rawPhoneNumber));
        }

        return normalized;
    }
}
