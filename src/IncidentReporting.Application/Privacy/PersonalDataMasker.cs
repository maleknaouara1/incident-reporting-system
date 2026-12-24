using System.Text.RegularExpressions;
using IncidentReporting.Application.AI.Safety;

namespace IncidentReporting.Application.Privacy;

// Masks emails, phones, IBANs, cards and the given names. Names of people without an account
// cannot be recognised: free text is cleaned as far as possible, which is not a proof of anonymity.
public static class PersonalDataMasker
{
    public static string Mask(string? text, IEnumerable<string> names)
    {
        var result = PiiRedactor.Redact(text);
        foreach (var name in names.Select(n => n.Trim()).Distinct().OrderByDescending(n => n.Length))
            result = MaskName(result, name);
        return result;
    }

    // One person only: the rest of the text is left as it is
    public static string MaskPerson(string text, string fullName, string email) =>
        MaskName(text.Replace(email, "[email]", StringComparison.OrdinalIgnoreCase), fullName.Trim());

    private static string MaskName(string text, string name) =>
        name.Length < 3 ? text : Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name)}(?![\p{{L}}\p{{N}}])", "[name]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
