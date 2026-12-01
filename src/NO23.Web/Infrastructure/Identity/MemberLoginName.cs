using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NO23.Web.Infrastructure.Identity;

public static class MemberLoginName
{
    private static readonly CultureInfo TurkishCulture =
        CultureInfo.GetCultureInfo("tr-TR");

    public static string BuildUserName(string firstName, string lastName)
    {
        return BuildUserName($"{firstName} {lastName}");
    }

    public static string BuildUserName(string fullName)
    {
        var normalizedName = Normalize(fullName);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedName));

        return $"member-{Convert.ToHexString(hash)}";
    }

    // Two members may share a full name: the first keeps the plain user name, later ones get "-2",
    // "-3"... Login tries every account for that name and signs in the one whose password matches.
    public static string BuildUserName(string fullName, int sequence) =>
        sequence <= 1 ? BuildUserName(fullName) : $"{BuildUserName(fullName)}-{sequence}";

    public static bool IsUserNameFor(string? userName, string fullName)
    {
        if (string.IsNullOrEmpty(userName)) return false;
        var baseName = BuildUserName(fullName);
        return userName.Equals(baseName, StringComparison.OrdinalIgnoreCase) ||
            (userName.StartsWith(baseName + "-", StringComparison.OrdinalIgnoreCase) &&
             int.TryParse(userName.AsSpan(baseName.Length + 1), out _));
    }

    // First free user name for this full name; keepUserId lets an existing account keep its own name.
    public static async Task<string> NextFreeUserNameAsync(
        Microsoft.AspNetCore.Identity.UserManager<NO23.Web.Domain.Entities.ApplicationUser> userManager,
        string firstName,
        string lastName,
        string? keepUserId = null)
    {
        var fullName = $"{firstName} {lastName}";
        for (var sequence = 1; ; sequence++)
        {
            var candidate = BuildUserName(fullName, sequence);
            var owner = await userManager.FindByNameAsync(candidate);
            if (owner is null || owner.Id == keepUserId) return candidate;
        }
    }

    // Digits of a Turkish phone number without the leading 0 / +90, e.g. "5550001234".
    public static string? PhoneKey(string? phone)
    {
        var digits = new string((phone ?? string.Empty).Where(char.IsDigit).ToArray());
        if (digits.StartsWith("90") && digits.Length == 12) digits = digits[2..];
        if (digits.StartsWith('0') && digits.Length == 11) digits = digits[1..];
        return digits.Length == 10 ? digits : null;
    }

    public static bool Matches(
        string fullName,
        string? firstName,
        string? lastName)
    {
        if (string.IsNullOrWhiteSpace(firstName) ||
            string.IsNullOrWhiteSpace(lastName))
        {
            return false;
        }

        return string.Equals(
            Normalize(fullName),
            Normalize($"{firstName} {lastName}"),
            StringComparison.Ordinal);
    }

    public static string CleanPart(string value)
    {
        return CollapseWhiteSpace(value);
    }

    private static string Normalize(string value)
    {
        return CollapseWhiteSpace(value).ToUpper(TurkishCulture);
    }

    private static string CollapseWhiteSpace(string value)
    {
        return string.Join(
            ' ',
            value.Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries));
    }
}
