using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Services;
using NO23.Web.ViewModels.Admin;

namespace NO23.Tests;

// Correcting a manual payment after the fact: taking back a collection entered by mistake and
// splitting what is still owed into a new installment plan.
public class ManualPaymentCorrectionTests
{
    private static DateOnly Today => DateOnly.FromDateTime(ClubTime.Now);

    [Fact]
    public async Task Undo_PutsTheInstallmentBackToAwaitingPaymentAndNotesWhoAndWhy()
    {
        await using var db = Db();
        var order = await SeedAsync(db, 130000, (130000, Today.AddDays(-47), Today));

        var error = await new ManualOrderPaymentService(db)
            .UndoInstallmentAsync(order.Id, order.PaymentInstallments.Single().Id, "Yanlış girildi", "admin@no23.com");

        Assert.Null(error);
        var installment = order.PaymentInstallments.Single();
        Assert.Null(installment.PaidOn);
        Assert.Null(installment.PaymentReference);
        Assert.Null(installment.RecordedByUserId);
        Assert.Equal(PaymentStatus.Pending, order.PaymentStatus);
        Assert.Equal(OrderStatus.Confirmed, order.Status);
        Assert.Contains("1. taksit tahsilatı (130.000,00 ₺", order.Notes);
        Assert.Contains("(admin@no23.com). Gerekçe: Yanlış girildi", order.Notes);
        Assert.StartsWith("Katalog bedeli", order.Notes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task Undo_NeedsAReason(string? reason)
    {
        await using var db = Db();
        var order = await SeedAsync(db, 100, (100, Today, Today));

        var error = await new ManualOrderPaymentService(db).UndoInstallmentAsync(order.Id, order.PaymentInstallments.Single().Id, reason, "admin");

        Assert.Equal("Tahsilatı neden geri aldığınızı yazın.", error);
        Assert.Equal(Today, order.PaymentInstallments.Single().PaidOn);
    }

    [Fact]
    public async Task Undo_IsRefusedForCancelledOrdersAndUncollectedInstallments()
    {
        await using var db = Db();
        var order = await SeedAsync(db, 100, (40, Today, Today), (60, Today, null));
        var service = new ManualOrderPaymentService(db);

        Assert.Equal("Bu taksitte geri alınacak bir tahsilat yok.",
            await service.UndoInstallmentAsync(order.Id, order.PaymentInstallments.Single(item => item.Number == 2).Id, "x", "admin"));

        order.Status = OrderStatus.Cancelled;
        await db.SaveChangesAsync();
        Assert.Equal("İptal veya iade edilen kayıtta tahsilat geri alınamaz.",
            await service.UndoInstallmentAsync(order.Id, order.PaymentInstallments.Single(item => item.Number == 1).Id, "x", "admin"));
        Assert.Equal(Today, order.PaymentInstallments.Single(item => item.Number == 1).PaidOn);
    }

    [Fact]
    public async Task Undo_IsRefusedWhenThePaymentStartedAKitchenPlan()
    {
        await using var db = Db();
        var member = new MemberProfile
        {
            ApplicationUser = new ApplicationUser { UserName = "kitchen@example.com", Email = "kitchen@example.com" },
            MembershipPackage = new MembershipPackage { Code = MembershipPackageCode.Pro, Name = "Pro", Audience = "Test", Description = "Test" }
        };
        var subscription = new KitchenSubscription
        {
            MemberProfile = member, Plan = KitchenSubscriptionPlan.FiveDays, SelectedMealSlotsMask = 4,
            PackageNameSnapshot = "5 gün", PackageDaysSnapshot = 5, PackagePriceSnapshot = 100,
            StartsOn = Today, EndsOn = Today.AddDays(4), Status = KitchenSubscriptionStatus.Active,
            KitchenSubscriptionPackage = new KitchenSubscriptionPackage { Name = "5 gün", Days = 5, Plan = KitchenSubscriptionPlan.FiveDays }
        };
        db.KitchenSubscriptions.Add(subscription);
        await db.SaveChangesAsync();
        var order = await SeedAsync(db, 100, (100, Today, Today));
        order.Type = OrderType.KitchenSubscription;
        order.KitchenSubscriptionId = subscription.Id;
        await db.SaveChangesAsync();

        var error = await new ManualOrderPaymentService(db).UndoInstallmentAsync(order.Id, order.PaymentInstallments.Single().Id, "x", "admin");

        Assert.Equal("Bu ödemeyle Kitchen paketi aktifleştirildiği için tahsilat geri alınamaz.", error);
        Assert.Equal(PaymentStatus.Paid, order.PaymentStatus);
    }

    [Fact]
    public async Task Replan_SplitsTheWholeDebtAndKeepsCollectionsEnteredWithIt()
    {
        await using var db = Db();
        var order = await SeedAsync(db, 130000, (130000, Today.AddDays(-47), null));

        var error = await new ManualOrderPaymentService(db).ReplanInstallmentsAsync(order.Id,
        [
            Row(43333.33m, Today.AddDays(-47), Today.AddDays(-47)),
            Row(43333.33m, Today.AddDays(-17)),
            Row(43333.34m, Today.AddDays(13))
        ], "admin-id", "admin@no23.com");

        Assert.Null(error);
        var rows = order.PaymentInstallments.OrderBy(item => item.Number).ToList();
        Assert.Equal([1, 2, 3], rows.Select(item => item.Number));
        Assert.Equal([43333.33m, 43333.33m, 43333.34m], rows.Select(item => item.Amount));
        Assert.Equal(Today.AddDays(-47), rows[0].PaidOn);
        Assert.Equal("admin-id", rows[0].RecordedByUserId);
        Assert.Null(rows[1].PaidOn);
        Assert.Null(rows[1].RecordedByUserId);
        Assert.Equal(PaymentStatus.Pending, order.PaymentStatus);
        Assert.Contains("kalan 130.000,00 ₺ 3 taksite bölündü (admin@no23.com).", order.Notes);
        Assert.Equal(3, await db.OrderPaymentInstallments.CountAsync());
    }

    [Fact]
    public async Task Replan_LeavesCollectedInstallmentsAndNumbersTheNewOnesAfterThem()
    {
        await using var db = Db();
        var order = await SeedAsync(db, 100, (40, Today.AddMonths(-1), Today.AddMonths(-1)), (60, Today, null));

        var error = await new ManualOrderPaymentService(db).ReplanInstallmentsAsync(order.Id,
            [Row(30, Today), Row(30, Today.AddMonths(1))], "admin-id", null);

        Assert.Null(error);
        var rows = order.PaymentInstallments.OrderBy(item => item.Number).ToList();
        Assert.Equal([1, 2, 3], rows.Select(item => item.Number));
        Assert.Equal([40m, 30m, 30m], rows.Select(item => item.Amount));
        Assert.Equal(Today.AddMonths(-1), rows[0].PaidOn);
        Assert.Equal("ref-1", rows[0].PaymentReference);
    }

    [Fact]
    public async Task Replan_RefusesAPlanThatDoesNotAddUpToWhatIsOwed()
    {
        await using var db = Db();
        var order = await SeedAsync(db, 100, (40, Today, Today), (60, Today, null));

        var error = await new ManualOrderPaymentService(db).ReplanInstallmentsAsync(order.Id,
            [Row(30, Today), Row(40, Today.AddMonths(1))], "admin-id", null);

        Assert.Equal("Taksit tutarlarının toplamı kalan tutarla (60,00 ₺) aynı olmalıdır.", error);
        Assert.Equal([40m, 60m], order.PaymentInstallments.OrderBy(item => item.Number).Select(item => item.Amount));
    }

    [Fact]
    public async Task Replan_RefusesFutureCollectionsAndDueDatesOutOfOrder()
    {
        await using var db = Db();
        var order = await SeedAsync(db, 100, (100, Today, null));
        var service = new ManualOrderPaymentService(db);

        Assert.Equal("Tahsilat tarihi gelecekte olamaz.",
            await service.ReplanInstallmentsAsync(order.Id, [Row(100, Today, Today.AddDays(1))], "admin", null));
        Assert.Equal("Taksit vadeleri geçerli ve tarih sırasına uygun olmalıdır.",
            await service.ReplanInstallmentsAsync(order.Id, [Row(50, Today), Row(50, Today.AddDays(-1))], "admin", null));
        Assert.Equal("1. taksit için sıfırdan büyük, en fazla iki ondalıklı bir tutar girin.",
            await service.ReplanInstallmentsAsync(order.Id, [Row(100.001m, Today)], "admin", null));
        Assert.Single(order.PaymentInstallments);
    }

    [Fact]
    public async Task Replan_ThatCollectsEverythingMarksTheOrderPaidAndLeavesNothingToSplit()
    {
        await using var db = Db();
        var order = await SeedAsync(db, 100, (100, Today, null));
        var service = new ManualOrderPaymentService(db);

        Assert.Null(await service.ReplanInstallmentsAsync(order.Id, [Row(50, Today, Today), Row(50, Today, Today)], "admin", null));

        Assert.Equal(PaymentStatus.Paid, order.PaymentStatus);
        Assert.Equal("Bu kaydın tahsil edilmemiş tutarı yok.",
            await service.ReplanInstallmentsAsync(order.Id, [Row(100, Today)], "admin", null));
    }

    [Fact]
    public async Task Notes_KeepTheSaleDetailsAndTheNewestChangeWithinTheColumnLimit()
    {
        await using var db = Db();
        var order = await SeedAsync(db, 100, (100, Today, Today));
        order.Notes = "Katalog bedeli: 100,00 ₺. " + new string('x', 470);
        await db.SaveChangesAsync();

        Assert.Null(await new ManualOrderPaymentService(db).UndoInstallmentAsync(order.Id, order.PaymentInstallments.Single().Id, "Yanlış girildi", "admin"));

        Assert.True(order.Notes!.Length <= 500);
        Assert.StartsWith("Katalog bedeli: 100,00 ₺.", order.Notes);
        Assert.EndsWith("Gerekçe: Yanlış girildi", order.Notes);
    }

    [Fact]
    public async Task OneTimeVariantWithoutADuration_IsRefused()
    {
        await using var db = Db();
        var package = new ServicePackage
        {
            Slug = "duet-test", Name = "DÜET", Subtitle = "Test", Description = "Test",
            Category = ServicePackageCategory.PersonalTraining, IsActive = true
        };
        db.ServicePackages.Add(package);
        await db.SaveChangesAsync();
        var controller = new NO23.Web.Areas.Admin.Controllers.ServicePackagesController(db);

        var result = await controller.CreateVariant(new ServicePackageVariantFormViewModel
        {
            ServicePackageId = package.Id, Name = "70 Ders · Kişi Başı", BillingType = ServicePackageBillingType.OneTime,
            TotalPrice = 77000, PersonalTrainingSessionCount = 70
        });

        Assert.IsType<ViewResult>(result);
        Assert.Contains(controller.ModelState[nameof(ServicePackageVariantFormViewModel.DurationDays)]!.Errors,
            error => error.ErrorMessage == "Paketin geçerlilik süresini ay veya gün olarak girin.");
        Assert.Empty(await db.ServicePackageVariants.ToListAsync());
    }

    private static PaymentInstallmentInputViewModel Row(decimal amount, DateOnly due, DateOnly? paidOn = null) =>
        new() { Amount = amount, DueDate = due, PaidOn = paidOn };

    private static async Task<Order> SeedAsync(ApplicationDbContext db, decimal total,
        params (decimal Amount, DateOnly Due, DateOnly? PaidOn)[] installments)
    {
        var order = new Order
        {
            OrderNumber = $"NO23-PK-{Guid.NewGuid():N}"[..40], Type = OrderType.ServicePackagePurchase,
            IsManualPayment = true, PaymentMethod = PaymentMethod.CreditCard, Status = OrderStatus.Confirmed,
            Subtotal = total, Total = total, Notes = $"Katalog bedeli: {total:N2} ₺.",
            PaymentStatus = installments.All(item => item.PaidOn.HasValue) ? PaymentStatus.Paid : PaymentStatus.Pending,
            PaymentInstallments = installments.Select((item, index) => new OrderPaymentInstallment
            {
                Number = index + 1, Amount = item.Amount, DueDate = item.Due, PaidOn = item.PaidOn,
                PaymentReference = item.PaidOn.HasValue ? $"ref-{index + 1}" : null,
                RecordedByUserId = item.PaidOn.HasValue ? "admin-original" : null
            }).ToList()
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync();
        return order;
    }

    private static ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
