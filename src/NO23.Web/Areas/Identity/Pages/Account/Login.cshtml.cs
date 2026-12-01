using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Data.Seed;
using NO23.Web.Domain.Entities;
using NO23.Web.Infrastructure.Identity;

namespace NO23.Web.Areas.Identity.Pages.Account;

public class LoginModel(
    SignInManager<ApplicationUser> signInManager,
    ApplicationDbContext dbContext) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty]
    public string? ReturnUrl { get; set; }

    [TempData]
    public string? ErrorMessage { get; set; }

    public void OnGet(string? returnUrl = null)
    {
        ReturnUrl = returnUrl;

        if (!string.IsNullOrWhiteSpace(ErrorMessage))
        {
            ModelState.AddModelError(string.Empty, ErrorMessage);
        }
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        ReturnUrl = returnUrl ?? ReturnUrl;

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var candidates = await FindCandidatesAsync(Input.Identifier);
        var signedInUser = candidates.Count == 1 ? candidates[0] : null;
        if (candidates.Count > 1)
        {
            // Same name (or a shared family phone): sign in the account whose password matches.
            var matching = new List<ApplicationUser>();
            foreach (var candidate in candidates)
                if (await signInManager.UserManager.CheckPasswordAsync(candidate, Input.Password))
                    matching.Add(candidate);

            if (matching.Count > 1)
            {
                ModelState.AddModelError(string.Empty,
                    "Bu bilgilerle birden fazla hesap eşleşti. Lütfen e-posta adresinle giriş yap ya da kulüple iletişime geç.");
                return Page();
            }

            if (matching.Count == 0)
            {
                foreach (var candidate in candidates)
                    await signInManager.UserManager.AccessFailedAsync(candidate);
            }

            signedInUser = matching.SingleOrDefault();
        }

        var result = signedInUser is null
            ? Microsoft.AspNetCore.Identity.SignInResult.Failed
            : await signInManager.PasswordSignInAsync(
                signedInUser,
                Input.Password,
                Input.RememberMe,
                lockoutOnFailure: true);

        if (result.Succeeded)
        {
            if (await signInManager.UserManager.IsInRoleAsync(
                    signedInUser!,
                    ApplicationRoles.Admin))
            {
                return LocalRedirect("~/Admin/Dashboard");
            }

            if (await signInManager.UserManager.IsInRoleAsync(
                    signedInUser!,
                    ApplicationRoles.Trainer))
            {
                if (!string.IsNullOrWhiteSpace(ReturnUrl) &&
                    Url.IsLocalUrl(ReturnUrl))
                {
                    return LocalRedirect(ReturnUrl);
                }

                return LocalRedirect("~/Trainer/Dashboard");
            }

            if (await signInManager.UserManager.IsInRoleAsync(
                    signedInUser!,
                    ApplicationRoles.Member))
            {
                if (!string.IsNullOrWhiteSpace(ReturnUrl) &&
                    Url.IsLocalUrl(ReturnUrl))
                {
                    return LocalRedirect(ReturnUrl);
                }

                return LocalRedirect("~/Member/Home");
            }

            return LocalRedirect(ReturnUrl ?? Url.Content("~/"));
        }

        if (result.RequiresTwoFactor)
        {
            return RedirectToPage(
                "./LoginWith2fa",
                new
                {
                    ReturnUrl,
                    Input.RememberMe
                });
        }

        if (result.IsLockedOut)
        {
            ModelState.AddModelError(
                string.Empty,
                "Çok fazla başarısız giriş denemesi yapıldı. Lütfen daha sonra tekrar dene.");

            return Page();
        }

        ModelState.AddModelError(
            string.Empty,
            "Ad soyad, telefon, e-posta veya parola hatalı.");

        return Page();
    }

    private async Task<List<ApplicationUser>> FindCandidatesAsync(string identifier)
    {
        var cleanedIdentifier = MemberLoginName.CleanPart(identifier);

        if (cleanedIdentifier.Contains('@'))
        {
            var normalizedEmail = signInManager.UserManager.NormalizeEmail(cleanedIdentifier);
            return await signInManager.UserManager.Users
                .Where(user => user.NormalizedEmail == normalizedEmail)
                .Take(5)
                .ToListAsync();
        }

        // A phone number: members only, since family members may share one.
        if (MemberLoginName.PhoneKey(cleanedIdentifier) is { } phoneKey &&
            cleanedIdentifier.All(character => char.IsDigit(character) || character is ' ' or '+' or '-' or '(' or ')'))
        {
            var withPhones = await dbContext.MemberProfiles
                .AsNoTracking()
                .Where(profile => profile.ApplicationUser.PhoneNumber != null)
                .Select(profile => new { profile.ApplicationUserId, profile.ApplicationUser.PhoneNumber })
                .ToListAsync();
            var ids = withPhones
                .Where(member => MemberLoginName.PhoneKey(member.PhoneNumber) == phoneKey)
                .Select(member => member.ApplicationUserId)
                .ToList();
            return await signInManager.UserManager.Users.Where(user => ids.Contains(user.Id)).ToListAsync();
        }

        // A full name: every numbered account for that name, plus older accounts matched by name.
        var baseUserName = signInManager.UserManager.NormalizeName(MemberLoginName.BuildUserName(cleanedIdentifier));
        var byUserName = await signInManager.UserManager.Users
            .Where(user => user.NormalizedUserName != null &&
                (user.NormalizedUserName == baseUserName || user.NormalizedUserName.StartsWith(baseUserName + "-")))
            .ToListAsync();
        byUserName = byUserName.Where(user => MemberLoginName.IsUserNameFor(user.UserName, cleanedIdentifier)).ToList();
        if (byUserName.Count > 0)
        {
            return byUserName;
        }

        var legacyMembers = await dbContext.MemberProfiles
            .AsNoTracking()
            .Select(profile => new
            {
                profile.ApplicationUserId,
                profile.ApplicationUser.FirstName,
                profile.ApplicationUser.LastName
            })
            .ToListAsync();

        var matchingMemberIds = legacyMembers
            .Where(member => MemberLoginName.Matches(
                cleanedIdentifier,
                member.FirstName,
                member.LastName))
            .Select(member => member.ApplicationUserId)
            .ToList();

        return await signInManager.UserManager.Users.Where(user => matchingMemberIds.Contains(user.Id)).ToListAsync();
    }

    public class InputModel
    {
        [Required(ErrorMessage = "Ad soyad, telefon veya e-posta alanı zorunludur.")]
        [StringLength(161)]
        [Display(Name = "Ad soyad, telefon veya e-posta")]
        public string Identifier { get; set; } = string.Empty;

        [Required(ErrorMessage = "Parola alanı zorunludur.")]
        [DataType(DataType.Password)]
        [Display(Name = "Parola")]
        public string Password { get; set; } = string.Empty;

        [Display(Name = "Beni hatırla")]
        public bool RememberMe { get; set; }
    }
}
