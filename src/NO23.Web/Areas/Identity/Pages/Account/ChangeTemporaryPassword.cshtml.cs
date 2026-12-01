using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using NO23.Web.Data.Seed;
using NO23.Web.Domain.Entities;

namespace NO23.Web.Areas.Identity.Pages.Account;

// Shown after logging in with a temporary password an admin gave; the user picks their own password.
[Authorize]
public class ChangeTemporaryPasswordModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Challenge();
        return user.MustChangePassword ? Page() : await RedirectHomeAsync(user);
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Challenge();
        if (!ModelState.IsValid) return Page();

        if (string.Equals(Input.CurrentPassword, Input.NewPassword, StringComparison.Ordinal))
        {
            ModelState.AddModelError("Input.NewPassword", "Yeni parolan geçici paroladan farklı olmalı.");
            return Page();
        }

        var result = await userManager.ChangePasswordAsync(user, Input.CurrentPassword, Input.NewPassword);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Code == "PasswordMismatch" ? "Input.CurrentPassword" : string.Empty, error.Description);
            }
            return Page();
        }

        user.MustChangePassword = false;
        await userManager.UpdateAsync(user);
        await signInManager.RefreshSignInAsync(user);
        TempData["SuccessMessage"] = "Parolan güncellendi.";
        return await RedirectHomeAsync(user);
    }

    private async Task<IActionResult> RedirectHomeAsync(ApplicationUser user)
    {
        if (!string.IsNullOrWhiteSpace(ReturnUrl) && Url.IsLocalUrl(ReturnUrl)) return LocalRedirect(ReturnUrl);
        if (await userManager.IsInRoleAsync(user, ApplicationRoles.Admin)) return LocalRedirect("~/Admin/Dashboard");
        if (await userManager.IsInRoleAsync(user, ApplicationRoles.Trainer)) return LocalRedirect("~/Trainer/Dashboard");
        if (await userManager.IsInRoleAsync(user, ApplicationRoles.Member)) return LocalRedirect("~/Member/Home");
        return LocalRedirect("~/");
    }

    public class InputModel
    {
        [Required(ErrorMessage = "Geçici parolanı yazmalısın.")]
        [DataType(DataType.Password)]
        [Display(Name = "Geçici parola")]
        public string CurrentPassword { get; set; } = string.Empty;

        [Required(ErrorMessage = "Yeni parolanı yazmalısın.")]
        [StringLength(100, MinimumLength = 8, ErrorMessage = "Yeni parola en az 8 karakter olmalı.")]
        [DataType(DataType.Password)]
        [Display(Name = "Yeni parola")]
        public string NewPassword { get; set; } = string.Empty;

        [Required(ErrorMessage = "Yeni parolanı tekrar yazmalısın.")]
        [DataType(DataType.Password)]
        [Compare(nameof(NewPassword), ErrorMessage = "Parolalar aynı olmalı.")]
        [Display(Name = "Yeni parola tekrar")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }
}
