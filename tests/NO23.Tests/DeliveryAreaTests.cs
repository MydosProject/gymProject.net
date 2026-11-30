using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Data.Seed;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Services;
using NO23.Web.ViewModels.GuestOrders;
using NO23.Web.ViewModels.Member;

namespace NO23.Tests;

// Kitchen orders: pickup or delivery inside Bandırma (Balıkesir). Other products: anywhere in Turkey, no pickup.
public class DeliveryAreaTests
{
    [Theory]
    [InlineData("Balıkesir", "Bandırma", true)]
    [InlineData("BALIKESİR", "bandırma", true)]
    [InlineData(" Balıkesir ", " Bandırma ", true)]
    [InlineData("Balıkesir", "Gönen", false)]
    [InlineData("İstanbul", "Bandırma", false)]
    [InlineData("", "", false)]
    public void KitchenArea_IsBandirmaInBalikesir(string city, string district, bool inside) =>
        Assert.Equal(inside, DeliveryArea.IsInKitchenArea(city, district));

    [Fact]
    public void Rules_ByWhatIsInTheOrder()
    {
        const OrderDeliveryMethod address = OrderDeliveryMethod.AddressDelivery;
        const OrderDeliveryMethod pickup = OrderDeliveryMethod.ClubPickup;

        Assert.Null(DeliveryArea.Check(pickup, null, null, hasKitchen: true, hasOtherProducts: false));
        Assert.Null(DeliveryArea.Check(address, "Balıkesir", "Bandırma", hasKitchen: true, hasOtherProducts: false));
        Assert.Null(DeliveryArea.Check(address, "İzmir", "Karşıyaka", hasKitchen: false, hasOtherProducts: true));
        Assert.Null(DeliveryArea.Check(address, "Balıkesir", "Bandırma", hasKitchen: true, hasOtherProducts: true));

        Assert.Contains("yalnızca Bandırma (Balıkesir)", DeliveryArea.Check(address, "İstanbul", "Kadıköy", true, false));
        Assert.Contains("Salondan teslim yalnızca Kitchen", DeliveryArea.Check(pickup, null, null, false, true));
        Assert.Contains("salondan teslim seçilemez", DeliveryArea.Check(pickup, null, null, true, true));
        Assert.Contains("Sepetinde Kitchen ürünü", DeliveryArea.Check(address, "İzmir", "Karşıyaka", true, true));
    }

    [Fact]
    public async Task GuestShopOrder_GoesAnywhereInTurkey_ButIsNotPickedUp()
    {
        await using var db = Db();
        var product = new ShopProduct { Name = "Matara", Sku = "M-1", Category = "Test", UnitPrice = 100, StockQuantity = 5, IsActive = true };
        db.ShopProducts.Add(product);
        await db.SaveChangesAsync();
        var commerce = new CommerceService(db);

        var pickup = await commerce.CreateGuestShopOrderAsync(product.Id, 1, Input(OrderDeliveryMethod.ClubPickup, "", ""));
        var izmir = await commerce.CreateGuestShopOrderAsync(product.Id, 1, Input(OrderDeliveryMethod.AddressDelivery, "İzmir", "Karşıyaka"));

        Assert.False(pickup.Succeeded);
        Assert.Contains("Salondan teslim yalnızca Kitchen", pickup.ErrorMessage);
        Assert.True(izmir.Succeeded);
        var order = await db.Orders.SingleAsync();
        Assert.Equal(("İzmir", "Karşıyaka"), (order.DeliveryCity, order.DeliveryDistrict));
    }

    [Fact]
    public async Task GuestKitchenOrder_IsDeliveredOnlyInsideBandirma_OrPickedUp()
    {
        await using var db = Db();
        var meal = new KitchenMenuItem { Name = "Öğün", Ingredients = "", UnitPrice = 125, IsActive = true };
        db.KitchenMenuItems.Add(meal);
        await db.SaveChangesAsync();
        var commerce = new CommerceService(db);

        var istanbul = await commerce.CreateGuestKitchenOrderAsync(meal.Id, 1, Input(OrderDeliveryMethod.AddressDelivery, "İstanbul", "Kadıköy"));
        var bandirma = await commerce.CreateGuestKitchenOrderAsync(meal.Id, 1, Input(OrderDeliveryMethod.AddressDelivery, "Balıkesir", "Bandırma"));
        var pickup = await commerce.CreateGuestKitchenOrderAsync(meal.Id, 1, Input(OrderDeliveryMethod.ClubPickup, "", ""));

        Assert.False(istanbul.Succeeded);
        Assert.Equal("Kitchen siparişleri yalnızca Bandırma (Balıkesir) içine teslim edilir. Bu bölge dışındaysan salondan teslimi seçebilirsin.", istanbul.ErrorMessage);
        Assert.True(bandirma.Succeeded);
        Assert.True(pickup.Succeeded);
        Assert.Equal(2, await db.Orders.CountAsync());
    }

    [Fact]
    public async Task MemberCart_FollowsWhatIsInIt()
    {
        await using var db = Db();
        var package = ServicePackageSeed.Defaults.Single(x => x.Slug == "pro-membership");
        db.ServicePackages.Add(package);
        var product = new ShopProduct { Name = "Tişört", Sku = "T-1", Category = "Test", UnitPrice = 100, StockQuantity = 10, IsActive = true };
        var meal = new KitchenMenuItem { Name = "Öğle", UnitPrice = 100, IsActive = true };
        db.AddRange(product, meal);
        var commerce = new CommerceService(db);

        // A card order keeps the cart until payment, so each case gets its own member and cart.
        async Task<string> Cart(string login, bool kitchen, bool shop)
        {
            var member = new MemberProfile
            { ApplicationUser = new ApplicationUser { UserName = login, Email = $"{login}@example.test" }, MembershipPackage = package.MembershipPackage! };
            db.MemberProfiles.Add(member);
            await db.SaveChangesAsync();
            if (kitchen) Assert.True((await commerce.AddKitchenMenuItemToCartAsync(member.ApplicationUserId, meal.Id, 1)).Succeeded);
            if (shop) Assert.True((await commerce.AddShopProductToCartAsync(member.ApplicationUserId, product.Id, 1)).Succeeded);
            return member.ApplicationUserId;
        }

        // Kitchen only: pickup is fine.
        var kitchenOnly = await Cart("kitchen", kitchen: true, shop: false);
        Assert.Null((await commerce.CreateOneTimeOrderFromCartAsync(kitchenOnly, Delivery(OrderDeliveryMethod.ClubPickup, "", ""))).ErrorMessage);

        // Kitchen + Shop: no pickup, and the address must be in Bandırma.
        var mixed = await Cart("mixed", kitchen: true, shop: true);
        var mixedPickup = await commerce.CreateOneTimeOrderFromCartAsync(mixed, Delivery(OrderDeliveryMethod.ClubPickup, "", ""));
        var mixedIzmir = await commerce.CreateOneTimeOrderFromCartAsync(mixed, Delivery(OrderDeliveryMethod.AddressDelivery, "İzmir", "Karşıyaka"));
        Assert.Contains("salondan teslim seçilemez", mixedPickup.ErrorMessage);
        Assert.Contains("Sepetinde Kitchen ürünü", mixedIzmir.ErrorMessage);
        Assert.Null((await commerce.CreateOneTimeOrderFromCartAsync(mixed, Delivery(OrderDeliveryMethod.AddressDelivery, "Balıkesir", "Bandırma"))).ErrorMessage);

        // Shop only: anywhere in Turkey, never picked up.
        var shopOnly = await Cart("shop", kitchen: false, shop: true);
        Assert.Contains("Salondan teslim yalnızca Kitchen", (await commerce.CreateOneTimeOrderFromCartAsync(shopOnly, Delivery(OrderDeliveryMethod.ClubPickup, "", ""))).ErrorMessage);
        Assert.Null((await commerce.CreateOneTimeOrderFromCartAsync(shopOnly, Delivery(OrderDeliveryMethod.AddressDelivery, "İzmir", "Karşıyaka"))).ErrorMessage);

        Assert.Equal(3, await db.Orders.CountAsync());
    }

    [Fact]
    public void KitchenPackageCheckout_ShowsTheAreaErrorOnTheDistrict()
    {
        KitchenCheckoutViewModel Checkout(string city, string district) => new()
        {
            KitchenSubscriptionId = 1, DeliveryMethod = OrderDeliveryMethod.AddressDelivery, FullName = "Test",
            PhoneNumber = "05555555555", AddressLine = "Test adresi", City = city, District = district
        };

        var outside = Validate(Checkout("İstanbul", "Kadıköy"));
        var inside = Validate(Checkout("Balıkesir", "Bandırma"));

        var error = Assert.Single(outside);
        Assert.Equal([nameof(KitchenCheckoutViewModel.District)], error.MemberNames);
        Assert.Empty(inside);
    }

    private static GuestOrderInputViewModel Input(OrderDeliveryMethod method, string city, string district) => new()
    {
        DeliveryMethod = method, FullName = "Test Kullanıcı", Email = "test@example.com", PhoneNumber = "05555555555",
        AddressLine = method == OrderDeliveryMethod.AddressDelivery ? "Test adresi" : "", City = city, District = district,
        DeliveryDate = DateOnly.FromDateTime(DateTime.Today.AddDays(1)), DeliveryTimeSlot = "10:00-13:00"
    };

    private static DeliveryDetails Delivery(OrderDeliveryMethod method, string city, string district) => new()
    {
        DeliveryMethod = method, FullName = "Test Üye", PhoneNumber = "05555555555",
        AddressLine = method == OrderDeliveryMethod.AddressDelivery ? "Test adresi" : "", City = city, District = district
    };

    private static List<ValidationResult> Validate(object model)
    {
        var errors = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), errors, validateAllProperties: true);
        return errors;
    }

    private static ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
