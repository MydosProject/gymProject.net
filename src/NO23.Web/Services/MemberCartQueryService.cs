using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NO23.Web.Data;
using NO23.Web.Domain.Enums;
using NO23.Web.Services.Payments;
using NO23.Web.ViewModels.Member;

namespace NO23.Web.Services;

public class MemberCartQueryService(
    ApplicationDbContext dbContext,
    IOptions<IyzicoOptions> paymentOptions,
    IOptions<ClubPickupOptions> clubPickupOptions)
{
    private readonly IyzicoOptions paymentSettings = paymentOptions.Value;
    private readonly ClubPickupOptions clubPickupSettings = clubPickupOptions.Value;

    public async Task<int> GetItemCountAsync(string userId)
    {
        return await dbContext.CartItems
            .AsNoTracking()
            .Where(item =>
                item.ShoppingCart.MemberProfile.ApplicationUserId == userId)
            .SumAsync(item => (int?)item.Quantity) ?? 0;
    }

    public async Task<MemberCartPanelViewModel> BuildPanelAsync(
        string userId,
        CheckoutInputViewModel? checkoutInput = null)
    {
        var items = await dbContext.CartItems
            .AsNoTracking()
            .Where(item =>
                item.ShoppingCart.MemberProfile.ApplicationUserId == userId)
            .OrderBy(item => item.CreatedAtUtc)
            .Select(item => new CartItemViewModel
            {
                Id = item.Id,
                ItemType = item.ItemType.ToString(),
                ProductName = item.ProductName,
                RemovedIngredientNames = item.RemovedIngredientNames,
                AddedIngredientNames = item.AddedIngredientNames,
                UnitPrice = item.UnitPrice,
                Quantity = item.Quantity,
                LineTotal = item.UnitPrice * item.Quantity
            })
            .ToListAsync();

        // A fresh checkout starts with the member's own name and phone; they can still change them.
        var contact = checkoutInput is null
            ? await dbContext.Users.AsNoTracking()
                .Where(user => user.Id == userId)
                .Select(user => new { user.FirstName, user.LastName, user.PhoneNumber })
                .FirstOrDefaultAsync()
            : null;

        return new MemberCartPanelViewModel
        {
            CartItems = (await new MembershipPricingService(dbContext).GetAsync(userId)).ApplyTo(items),
            CheckoutInput = checkoutInput ?? new CheckoutInputViewModel
            {
                PaymentMethod = paymentSettings.Enabled ? PaymentMethod.CreditCard : PaymentMethod.Cash,
                FullName = $"{contact?.FirstName} {contact?.LastName}".Trim(),
                PhoneNumber = contact?.PhoneNumber ?? string.Empty
            },
            IsPaymentAvailable = paymentSettings.Enabled,
            ClubPickupDisplayName = clubPickupSettings.EffectiveDisplayName
        };
    }
}
