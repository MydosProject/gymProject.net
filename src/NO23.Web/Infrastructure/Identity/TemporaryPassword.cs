using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using NO23.Web.Domain.Entities;

namespace NO23.Web.Infrastructure.Identity;

// A password typed by an admin (new member, trainer, or a reset) is temporary: until the user picks
// their own, every page sends them to the change-password page.
public static class TemporaryPassword
{
    public const string ClaimType = "no23:must_change_password";
    public const string ChangePath = "/Identity/Account/ChangeTemporaryPassword";

    public static bool MustChange(this ClaimsPrincipal user) => user.HasClaim(ClaimType, "true");

    // Pages the user may still open before changing the password.
    private static readonly string[] AllowedPrefixes =
    [
        ChangePath, "/Identity/Account/Logout", "/Identity/Account/Login", "/lib/", "/css/", "/js/", "/images/", "/favicon"
    ];

    public static IApplicationBuilder UseTemporaryPasswordGate(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? string.Empty;
            if (context.User.Identity?.IsAuthenticated == true && context.User.MustChange() &&
                !AllowedPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                if (HttpMethods.IsGet(context.Request.Method))
                {
                    context.Response.Redirect($"{ChangePath}?returnUrl={Uri.EscapeDataString(context.Request.Path + context.Request.QueryString)}");
                }
                else
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                }
                return;
            }

            await next();
        });
}

public sealed class TemporaryPasswordClaimsFactory(
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole> roleManager,
    IOptions<IdentityOptions> options)
    : UserClaimsPrincipalFactory<ApplicationUser, IdentityRole>(userManager, roleManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(ApplicationUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);
        if (user.MustChangePassword)
        {
            identity.AddClaim(new Claim(TemporaryPassword.ClaimType, "true"));
        }
        return identity;
    }
}
