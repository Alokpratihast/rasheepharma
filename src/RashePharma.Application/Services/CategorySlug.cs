using System.Globalization;
using System.Text;

namespace RashePharma.Application.Services;

internal static class CategorySlug
{
    public static string Create(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var normalized = value
            .Trim()
            .Normalize(NormalizationForm.FormKD)
            .Replace("&", " and ", StringComparison.Ordinal)
            .ToLowerInvariant();

        var builder = new StringBuilder(Math.Min(normalized.Length, 200));
        var dashPending = false;

        foreach (var character in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                continue;

            if (char.IsAsciiLetterOrDigit(character))
            {
                if (dashPending && builder.Length > 0)
                    builder.Append('-');

                builder.Append(character);
                dashPending = false;
            }
            else
            {
                dashPending = true;
            }

            if (builder.Length >= 200)
                break;
        }

        return builder.ToString().Trim('-');
    }
}
