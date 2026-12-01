using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace NO23.Web.Infrastructure;

// Public forms anyone can post (guest orders, appointment requests, sign-up, password reset) are
// limited per IP so a script cannot flood orders or drain stock. Page views are never limited, and
// login is left out: accounts already lock after repeated wrong passwords.
public static class PublicFormRateLimit
{
    public const string PolicyName = "public-forms";
    public const int PermitLimit = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    public static IServiceCollection AddPublicFormRateLimit(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                context.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
                await context.HttpContext.Response.WriteAsync(
                    "Çok fazla deneme yapıldı. Lütfen birkaç dakika sonra tekrar dene.", cancellationToken);
            };
            options.AddPolicy(PolicyName, context => HttpMethods.IsPost(context.Request.Method)
                ? RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = PermitLimit, Window = Window, QueueLimit = 0 })
                : RateLimitPartition.GetNoLimiter("read"));
        });
}
