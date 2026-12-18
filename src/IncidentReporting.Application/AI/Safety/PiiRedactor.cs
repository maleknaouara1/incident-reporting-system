using System.Text.RegularExpressions;

namespace IncidentReporting.Application.AI.Safety;

// Masks personal data before text leaves the server for an AI provider.
// IP addresses, host names and error codes are kept: they are what makes an incident solvable.
public static partial class PiiRedactor
{
    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var result = EmailPattern().Replace(text, "[email]");
        result = IbanPattern().Replace(result, "[iban]");
        result = CardPattern().Replace(result, match => IsLuhnValid(match.Value) ? "[card]" : match.Value);
        result = PhonePattern().Replace(result, "[phone]");
        return result;
    }

    private static bool IsLuhnValid(string candidate)
    {
        var digits = candidate.Where(char.IsDigit).Select(c => c - '0').ToArray();
        if (digits.Length is < 13 or > 19)
            return false;

        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var digit = digits[digits.Length - 1 - i];
            if (i % 2 == 1)
            {
                digit *= 2;
                if (digit > 9) digit -= 9;
            }
            sum += digit;
        }
        return sum % 10 == 0;
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailPattern();

    // Country code, check digits, then 11 to 30 letters/digits, optionally grouped by 4
    [GeneratedRegex(@"\b[A-Z]{2}\d{2}(?:[ ]?[A-Z0-9]{4}){2,7}(?:[ ]?[A-Z0-9]{1,3})?\b")]
    private static partial Regex IbanPattern();

    [GeneratedRegex(@"\b(?:\d[ -]?){12,18}\d\b")]
    private static partial Regex CardPattern();

    // International (+33 6 12 34 56 78, +1 (555) 123-4567) or French national (06 12 34 56 78) numbers.
    // Strict on purpose: IP addresses, dates and ticket numbers must survive.
    [GeneratedRegex(@"(?<![\w.+])(?:\+\d{1,3}[ .-]?\(?\d{1,4}\)?(?:[ .-]?\d{2,4}){2,5}|0[1-9](?:[ .-]?\d{2}){4})(?![\w.])")]
    private static partial Regex PhonePattern();
}
