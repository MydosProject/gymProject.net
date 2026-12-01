using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Infrastructure.Identity;
using NO23.Web.Infrastructure.Validation;
using NO23.Web.Services;
using NO23.Web.ViewModels.GuestOrders;
using NO23.Web.ViewModels.Member;

namespace NO23.Tests;

// Fixes from the end-to-end review: same-name members, unpaid orders, cash with pickup only, whole last
// membership day, one-to-one request dates and late cancellation, stock races, paid manual orders,
// phone numbers and class booking hints.
public class BusinessRuleFixesTests
{
    [Fact]
    public void SameNamedMembers_GetNumberedUserNames_ThatLoginStillRecognises()
    {
        var first = MemberLoginName.BuildUserName("Mehmet Yılmaz", 1);
        var second = MemberLoginName.BuildUserName("Mehmet Yılmaz", 2);

        Assert.Equal(MemberLoginName.BuildUserName("Mehmet Yılmaz"), first);
        Assert.Equal(first + "-2", second);
        Assert.True(MemberLoginName.IsUserNameFor(second, "mehmet  yılmaz"));
        Assert.False(MemberLoginName.IsUserNameFor(second, "Mehmet Yıldız"));
        Assert.False(MemberLoginName.IsUserNameFor(first + "-x", "Mehmet Yılmaz"));
        Assert.Equal(["5551234567", "5551234567", "5551234567", null], new[]
        {
            MemberLoginName.PhoneKey("0555 123 45 67"), MemberLoginName.PhoneKey("+90 555 123 45 67"),
            MemberLoginName.PhoneKey("5551234567"), MemberLoginName.PhoneKey("12")
        });
    }

    [Fact]
    public async Task UnpaidCashOrders_AreCancelledAfterThreeDays_AndStockReturns()
    {
        await using var db = Db();
        var product = new ShopProduct { Name = "Matara", Sku = "M-1", Category = "Test", UnitPrice = 100, StockQuantity = 7, IsActive = true };
        var now = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
        Order Unpaid(string number, int daysOld, DateOnly? deliveryDate = null, bool manual = true)
        {
            var order = new Order
            {
                OrderNumber = number, Type = OrderType.OneTime, IsManualPayment = manual, CreatedAtUtc = now.AddDays(-daysOld),
                DeliveryDate = deliveryDate, Items = [new() { ItemType = CartItemType.ShopProduct, ShopProduct = product, ProductName = "Matara", Quantity = 1, UnitPrice = 100, LineTotal = 100 }]
            };
            if (manual) order.PaymentInstallments.Add(new() { Number = 1, Amount = 100, DueDate = DateOnly.FromDateTime(order.CreatedAtUtc) });
            return order;
        }
        var old = Unpaid("OLD", 4, new DateOnly(2026, 12, 7));
        var recent = Unpaid("RECENT", 1);
        var futureDelivery = Unpaid("FUTURE", 5, new DateOnly(2026, 12, 12));
        var card = Unpaid("CARD", 5, manual: false);
        var partlyPaid = Unpaid("PART", 5);
        partlyPaid.PaymentInstallments.Single().PaidOn = new DateOnly(2026, 12, 6);
        db.Orders.AddRange(old, recent, futureDelivery, card, partlyPaid);
        await db.SaveChangesAsync();

        var expired = await UnpaidOrderExpiry.ExpireAsync(db, now);

        Assert.Equal(1, expired);
        Assert.Equal((OrderStatus.Cancelled, PaymentStatus.Expired), (old.Status, old.PaymentStatus));
        Assert.NotNull(old.StockRestoredAtUtc);
        Assert.Equal(8, product.StockQuantity);
        Assert.All([recent, futureDelivery, card, partlyPaid], order => Assert.Equal(OrderStatus.Pending, order.Status));
    }

    [Fact]
    public async Task Cash_GoesWithClubPickupOnly_ForOneTimeOrders()
    {
        await using var db = Db();
        var meal = new KitchenMenuItem { Name = "Öğün", Ingredients = "", UnitPrice = 125, IsActive = true };
        db.KitchenMenuItems.Add(meal);
        await db.SaveChangesAsync();
        var commerce = new CommerceService(db);
        GuestOrderInputViewModel Input(OrderDeliveryMethod delivery) => new()
        {
            PaymentMethod = PaymentMethod.Cash, DeliveryMethod = delivery, FullName = "Test", Email = "t@example.com",
            PhoneNumber = "05551234567", AddressLine = "Adres", City = "Balıkesir", District = "Bandırma"
        };

        var delivered = await commerce.CreateGuestKitchenOrderAsync(meal.Id, 1, Input(OrderDeliveryMethod.AddressDelivery));
        var pickedUp = await commerce.CreateGuestKitchenOrderAsync(meal.Id, 1, Input(OrderDeliveryMethod.ClubPickup));

        Assert.Contains("Nakit ödeme yalnızca salondan teslim", delivered.ErrorMessage);
        Assert.True(pickedUp.Succeeded);
        Assert.Null(DeliveryArea.CheckPayment(PaymentMethod.BankTransfer, OrderDeliveryMethod.AddressDelivery));
    }

    [Theory]
    [InlineData(2026, 12, 30, 15, 2, "2026-12-30T20:59:59Z")] // 18:02 in Istanbul → same day
    [InlineData(2026, 12, 30, 22, 30, "2026-12-31T20:59:59Z")] // 01:30 next day in Istanbul → that day
    public void MembershipRunsToTheEndOfItsLastClubDay(int year, int month, int day, int hour, int minute, string expected)
    {
        var end = MemberPackageEntitlement.EndOfClubDay(new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Utc));

        Assert.Equal(DateTime.Parse(expected).ToUniversalTime(), end);
    }

    [Fact]
    public async Task OneToOneRequests_StayInsideThePackage_AndCannotBeCancelledLate()
    {
        await using var db = Db();
        var member = Member("selin", "Selin", "Kaya");
        member.MembershipPackage.IncludesPersonalTrainingSupport = true;
        member.MembershipStartsAtUtc = DateTime.UtcNow.AddDays(-1);
        member.MembershipEndsAtUtc = MemberPackageEntitlement.EndOfClubDay(DateTime.UtcNow.AddDays(20));
        CategoryCreditService.Initialize(member, new ServicePackageVariant { PersonalTrainingSessionCount = 4 }, "test");
        var trainer = new Trainer { FirstName = "Deniz", LastName = "Arslan", Specialty = "PT", IsActive = true };
        db.AddRange(member, trainer);
        await db.SaveChangesAsync();
        var service = new PersonalTrainingRequestService(db, new ClubClock(TimeProvider.System));
        var lastDay = DateOnly.FromDateTime(ClubTime.ToLocal(member.MembershipEndsAtUtc!.Value));
        PersonalTrainingRequestInputViewModel Request(DateOnly date) => new()
        {
            TrainerId = trainer.Id, PreferredDate = date, PreferredTimeWindow = PersonalTrainingRequestService.PreferredTimeWindows[0]
        };

        var tooLate = await service.CreateAsync(member.ApplicationUserId, Request(lastDay.AddDays(1)));
        var onLastDay = await service.CreateAsync(member.ApplicationUserId, Request(lastDay));

        Assert.Contains("bu tarihe kadar bir gün seçmelisin", tooLate.ErrorMessage);
        Assert.True(onLastDay.Succeeded);

        var request = await db.PersonalTrainingRequests.SingleAsync();
        request.Status = PersonalTrainingRequestStatus.Scheduled;
        request.ScheduledAtUtc = DateTime.UtcNow.AddHours(5);
        await db.SaveChangesAsync();

        var lateCancel = await service.CancelByMemberAsync(member.ApplicationUserId, request.Id);

        Assert.Contains("en geç 24 saat önce", lateCancel.ErrorMessage);
        Assert.Equal(PersonalTrainingRequestStatus.Scheduled, request.Status);
    }

    [Fact]
    public async Task TwoOrdersForTheLastItem_OnlyOneSucceeds()
    {
        var name = Guid.NewGuid().ToString();
        await using (var seed = Db(name))
        {
            seed.ShopProducts.Add(new ShopProduct { Name = "Son ürün", Sku = "S-1", Category = "Test", UnitPrice = 100, StockQuantity = 1, IsActive = true });
            await seed.SaveChangesAsync();
        }
        await using var first = Db(name);
        await using var second = Db(name);
        var productId = await first.ShopProducts.Select(product => product.Id).SingleAsync();
        await second.ShopProducts.SingleAsync(); // the second customer has already read "1 in stock"
        GuestOrderInputViewModel Input() => new()
        {
            PaymentMethod = PaymentMethod.BankTransfer, FullName = "Test", Email = "t@example.com", PhoneNumber = "05551234567",
            AddressLine = "Adres", City = "İzmir", District = "Karşıyaka"
        };

        var winner = await new CommerceService(first).CreateGuestShopOrderAsync(productId, 1, Input());
        var loser = await new CommerceService(second).CreateGuestShopOrderAsync(productId, 1, Input());

        Assert.True(winner.Succeeded);
        Assert.Equal("Ürünün stoğu bu sırada değişti. Sepetini kontrol edip tekrar dene.", loser.ErrorMessage);
        // (Postgres rolls the losing order back with the failed save; the in-memory test store is not
        // transactional, so only the stock is checked here.)
        await using var check = Db(name);
        Assert.Equal(0, await check.ShopProducts.Select(product => product.StockQuantity).SingleAsync());
    }

    [Fact]
    public async Task FullyCollectedManualOrder_IsConfirmed()
    {
        await using var db = Db();
        var order = new Order { OrderNumber = "NO23-K-1", Type = OrderType.OneTime, IsManualPayment = true, PaymentMethod = PaymentMethod.Cash, Total = 100 };
        order.PaymentInstallments.Add(new() { Number = 1, Amount = 100, DueDate = DateOnly.FromDateTime(ClubTime.Today) });
        db.Orders.Add(order);
        await db.SaveChangesAsync();

        var error = await new ManualOrderPaymentService(db).RecordInstallmentAsync(order.Id, order.PaymentInstallments.Single().Id,
            DateOnly.FromDateTime(ClubTime.Today), "KASA-1", "admin");

        Assert.Null(error);
        Assert.Equal((PaymentStatus.Paid, OrderStatus.Confirmed), (order.PaymentStatus, order.Status));
    }

    [Theory]
    [InlineData("0555 123 45 67", true)]
    [InlineData("+90 (555) 123-45-67", true)]
    [InlineData("0266 715 00 00", true)]
    [InlineData("+44 20 7946 0958", true)]
    [InlineData("", true)]
    [InlineData("12", false)]
    [InlineData("0555 123 45", false)]
    [InlineData("0155 123 45 67", false)]
    [InlineData("telefonum yok", false)]
    public void PhoneNumbers_MustBeCallable(string phone, bool valid) =>
        Assert.Equal(valid, new TurkishPhoneAttribute().IsValid(phone));

    [Fact]
    public void ClassCards_KnowWhenThereIsNoCredit()
    {
        var credits = new LessonCreditSummary
        {
            HasCategoryAccounts = true,
            Categories = [new(LessonCategory.PersonalTraining, 12, 0, 11, 9, 2, 1, null), new(LessonCategory.Performance, 0, 0, 0, 0, 0, 0, null)]
        };

        Assert.True(credits.CanBook(LessonCategory.PersonalTraining));
        Assert.False(credits.CanBook(LessonCategory.Performance));
        Assert.True(credits.CanBook(LessonCategory.Reformer)); // no row: unknown, left to the server
        Assert.True(new LessonCreditSummary().CanBook(LessonCategory.Performance));
    }

    private static MemberProfile Member(string login, string firstName, string lastName) => new()
    {
        ApplicationUser = new ApplicationUser { UserName = $"{login}@test.local", Email = $"{login}@test.local", FirstName = firstName, LastName = lastName },
        MembershipPackage = new MembershipPackage { Code = MembershipPackageCode.Pro, Name = "Pro", Audience = "Test", Description = "Test" }
    };

    private static ApplicationDbContext Db(string? name = null) => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(name ?? Guid.NewGuid().ToString()).Options);
}
