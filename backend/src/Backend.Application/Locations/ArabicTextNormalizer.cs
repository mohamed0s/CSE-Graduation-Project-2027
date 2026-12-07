using System.Text;

namespace Backend.Application.Locations;

/// <summary>
/// Normalizes Arabic text for accent-insensitive and variant-insensitive search matching.
/// </summary>
public static class ArabicTextNormalizer
{
    public static string Normalize(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            // Strip Arabic diacritics (harakat, shadda, sukun, dagger alef)
            if ((ch >= '\u064B' && ch <= '\u065F') || ch == '\u0670')
            {
                continue;
            }

            var normalized = ch switch
            {
                '\u0623' or '\u0625' or '\u0622' => '\u0627', // أ, إ, آ -> ا
                '\u0649' => '\u064A',                         // ى -> ي
                '\u0629' => '\u0647',                         // ة -> ه
                _ => ch
            };

            sb.Append(normalized);
        }

        return sb.ToString();
    }
}
