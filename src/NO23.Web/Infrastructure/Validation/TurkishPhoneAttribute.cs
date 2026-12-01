using System.ComponentModel.DataAnnotations;

namespace NO23.Web.Infrastructure.Validation;

// A phone number the club can actually call back: a Turkish mobile or landline (0555 123 45 67,
// +90 555 123 45 67, 0266 ...) or an international number written with "+" (8–15 digits).
// Empty values are left to [Required].
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class TurkishPhoneAttribute : ValidationAttribute
{
    public TurkishPhoneAttribute()
    {
        ErrorMessage = "Geçerli bir telefon numarası gir (ör. 0555 123 45 67).";
    }

    public override bool IsValid(object? value) =>
        value is not string text || string.IsNullOrWhiteSpace(text) || IsValidPhone(text);

    public static bool IsValidPhone(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Any(character => !char.IsDigit(character) && character is not (' ' or '+' or '-' or '(' or ')' or '.')))
        {
            return false;
        }

        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        if (trimmed.StartsWith('+') && !trimmed.StartsWith("+90"))
        {
            return digits.Length is >= 8 and <= 15;
        }

        if (digits.StartsWith("90") && digits.Length == 12) digits = digits[2..];
        if (digits.StartsWith('0') && digits.Length == 11) digits = digits[1..];
        return digits.Length == 10 && digits[0] is >= '2' and <= '5';
    }
}
