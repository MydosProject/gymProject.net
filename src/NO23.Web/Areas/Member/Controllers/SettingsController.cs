using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using NO23.Web.Data.Seed;
using NO23.Web.Domain.Entities;
using NO23.Web.ViewModels.Member;

namespace NO23.Web.Areas.Member.Controllers;

[Area("Member")]
[Authorize(Roles = ApplicationRoles.Member)]
public class SettingsController(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var user = await userManager.GetUserAsync(User);

        return user is null
            ? Challenge()
            : View(await BuildViewModelAsync(user));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangePassword(
        [Bind(Prefix = "ChangePassword")] ChangePasswordInputViewModel input)
    {
        var user = await userManager.GetUserAsync(User);

        if (user is null)
        {
            return Challenge();
        }

        if (!ModelState.IsValid)
        {
            return View("Index", await BuildViewModelAsync(user, input));
        }

        var result = await userManager.ChangePasswordAsync(
            user,
            input.CurrentPassword,
            input.NewPassword);

        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                var field = error.Code == "PasswordMismatch"
                    ? "ChangePassword.CurrentPassword"
                    : string.Empty;

                ModelState.AddModelError(field, error.Description);
            }

            return View("Index", await BuildViewModelAsync(user, input));
        }

        if (user.MustChangePassword)
        {
            user.MustChangePassword = false;
            await userManager.UpdateAsync(user);
        }

        await signInManager.RefreshSignInAsync(user);

        TempData["SuccessMessage"] = "Şifren başarıyla güncellendi.";
        return RedirectToAction(nameof(Index));
    }

    private async Task<MemberAccountSettingsViewModel> BuildViewModelAsync(
        ApplicationUser user,
        ChangePasswordInputViewModel? input = null)
    {
        return new MemberAccountSettingsViewModel
        {
            Email = await userManager.GetEmailAsync(user) ?? string.Empty,
            PhoneNumber = await userManager.GetPhoneNumberAsync(user),
            EmailConfirmed = await userManager.IsEmailConfirmedAsync(user),
            TwoFactorEnabled = await userManager.GetTwoFactorEnabledAsync(user),
            HasPassword = await userManager.HasPasswordAsync(user),
            ChangePassword = input ?? new ChangePasswordInputViewModel()
        };
    }

}
