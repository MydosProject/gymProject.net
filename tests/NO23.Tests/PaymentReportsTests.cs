using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Services;

namespace NO23.Tests;

// Period reports on the admin payment page: week / month / last months / year compared with the period before.
public class PaymentReportsTests
{
    private static readonly DateOnly Today = new(2026, 12, 10); // a Thursday

    [Theory]
    [InlineData("week", "2026-12-07", "2026-12-10", "2026-11-30", "2026-12-03")]
    [InlineData("month", "2026-12-01", "2026-12-10", "2026-11-01", "2026-11-10")]
    [InlineData("last-month", "2026-11-01", "2026-11-30", "2026-10-01", "2026-10-31")]
    [InlineData("3m", "2026-09-11", "2026-12-10", "2026-06-11", "2026-09-10")]
    [InlineData("6m", "2026-06-11", "2026-12-10", "2025-12-11", "2026-06-10")]
    [InlineData("year", "2026-01-01", "2026-12-10", "2025-01-01", "2025-12-10")]
    [InlineData("nonsense", "2026-12-01", "2026-12-10", "2026-11-01", "2026-11-10")]
    public void Periods_CompareWithTheSameStretchBefore(string period, string start, string end, string previousStart, string previousEnd)
    {
        var window = PaymentReports.Resolve(period, null, null, Today);

        Assert.Equal((DateOnly.Parse(start), DateOnly.Parse(end)), (window.Range.Start, window.Range.End));
        Assert.Equal((DateOnly.Parse(previousStart), DateOnly.Parse(previousEnd)), (window.Previous.Start, window.Previous.End));
    }

    [Fact]
    public void CustomRange_IsPutInOrder_AndComparedWithAnEqualLengthBefore()
    {
        var window = PaymentReports.Resolve("custom", new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 1), Today);

        Assert.Equal(("custom", new ReportRange(new(2026, 12, 1), new(2026, 12, 10)), new ReportRange(new(2026, 11, 21), new(2026, 11, 30))),
            (window.Key, window.Range, window.Previous));
        Assert.Equal("month", PaymentReports.Resolve("custom", null, null, Today).Key);
        // End of a long month against a short one: 31 March compares with the whole of February.
        Assert.Equal(new ReportRange(new(2027, 2, 1), new(2027, 2, 28)), PaymentReports.Resolve("month", null, null, new(2027, 3, 31)).Previous);
    }

    [Fact]
    public async Task Report_TotalsBreakdownsAndComparison()
    {
        await using var db = Db();
        await SeedAsync(db);

        var report = await PaymentReports.BuildAsync(db, PaymentReports.Resolve("custom", new(2026, 12, 1), new(2026, 12, 10), Today));

        var now = report.Current;
        Assert.Equal((1400m, 2, 600m, 800m), (now.Collected, now.ReceiptCount, now.Expenses, now.Net));
        Assert.Equal((600m, 2, 2), (now.Sales, now.SalesCount, now.NewCustomers));
        Assert.Equal((1200m, 1000m), (now.DueAmount, now.DueCollected));
        Assert.Equal(1000m / 1200m, now.CollectionRate);

        var prior = report.Prior;
        Assert.Equal((1000m, 50m, 3000m, 1, 1, (decimal?)1m), (prior.Collected, prior.Expenses, prior.Sales, prior.SalesCount, prior.NewCustomers, prior.CollectionRate));

        Assert.Equal([("Birebir ders", 1000m), ("Shop", 300m), ("Kitchen menü", 100m)], report.ByCategory.Select(row => (row.Label, row.Amount)));
        Assert.Equal([("Nakit", 1000m), ("Kredi kartı", 400m)], report.ByMethod.Select(row => (row.Label, row.Amount)));
        Assert.Equal([("Kira", 500m), ("Faturalar (elektrik, su, internet)", 100m)], report.ExpensesByCategory.Select(row => (row.Label, row.Amount)));
        Assert.Equal([("Selin Kaya", 1000m), ("Efe Toru", 400m)], report.TopCustomers.Select(row => (row.Name, row.Collected)));
        Assert.Equal(1000m / 1400m, report.ByCategory[0].Share);

        Assert.Equal(BucketUnit.Day, report.Unit);
        Assert.Equal(10, report.Buckets.Count);
        Assert.Equal((400m, 0m), (report.Buckets[1].Collected, report.Buckets[1].Expenses)); // 2 December
        Assert.Equal((0m, 500m), (report.Buckets[0].Collected, report.Buckets[0].Expenses)); // 1 December
        Assert.Equal(1000m, report.Buckets[5].Collected); // 6 December
        Assert.Equal(now.Collected, report.Buckets.Sum(bucket => bucket.Collected));
    }

    [Fact]
    public async Task LongerPeriods_AreGroupedByWeekOrMonth()
    {
        await using var db = Db();
        await SeedAsync(db);

        var quarter = await PaymentReports.BuildAsync(db, PaymentReports.Resolve("3m", null, null, Today));
        var year = await PaymentReports.BuildAsync(db, PaymentReports.Resolve("year", null, null, Today));

        Assert.Equal(BucketUnit.Week, quarter.Unit);
        Assert.Equal(new DateOnly(2026, 9, 11), quarter.Buckets[0].Start);
        Assert.All(quarter.Buckets.Skip(1), bucket => Assert.Equal(DayOfWeek.Monday, bucket.Start.DayOfWeek));
        Assert.Equal(2400m, quarter.Buckets.Sum(bucket => bucket.Collected));

        Assert.Equal(BucketUnit.Month, year.Unit);
        Assert.Equal(12, year.Buckets.Count);
        Assert.Equal((1000m, 1400m), (year.Buckets[10].Collected, year.Buckets[11].Collected));
        Assert.Equal("Aralık 2026 (01.12–10.12)", year.Buckets[11].LongLabel);
    }

    private static async Task SeedAsync(ApplicationDbContext db)
    {
        var selin = Member("selin", "Selin", "Kaya");
        var efe = Member("efe", "Efe", "Toru");
        var package = new ServicePackageVariant { Name = "8 Ders", ServicePackage = new ServicePackage { Name = "Birebir", Slug = "birebir", Category = ServicePackageCategory.PersonalTraining } };

        var plan = new Order
        {
            OrderNumber = "NO23-PK-1", MemberProfile = selin, Type = OrderType.ServicePackagePurchase, ServicePackageVariant = package,
            IsManualPayment = true, PaymentMethod = PaymentMethod.Cash, Status = OrderStatus.Confirmed, Total = 3000, CreatedAtUtc = Utc(2026, 11, 25)
        };
        plan.PaymentInstallments.Add(new() { Number = 1, Amount = 1000, DueDate = new(2026, 11, 25), PaidOn = new(2026, 11, 25) });
        plan.PaymentInstallments.Add(new() { Number = 2, Amount = 1000, DueDate = new(2026, 12, 5), PaidOn = new(2026, 12, 6) });
        plan.PaymentInstallments.Add(new() { Number = 3, Amount = 1000, DueDate = new(2027, 1, 5) });

        var cart = new Order
        {
            OrderNumber = "NO23-2", MemberProfile = efe, Status = OrderStatus.Delivered, PaymentStatus = PaymentStatus.Paid, Total = 400, CreatedAtUtc = Utc(2026, 12, 2),
            Items =
            [
                new() { ItemType = CartItemType.ShopProduct, ProductName = "Tişört", Quantity = 1, UnitPrice = 300, LineTotal = 300 },
                new() { ItemType = CartItemType.KitchenMenuItem, ProductName = "Bowl", Quantity = 1, UnitPrice = 100, LineTotal = 100 }
            ]
        };
        cart.PaymentTransactions.Add(new() { PaymentStatus = PaymentStatus.Paid, Amount = 400, CompletedAtUtc = Utc(2026, 12, 2) });

        var refunded = new Order { OrderNumber = "NO23-3", MemberProfile = efe, Status = OrderStatus.Cancelled, PaymentStatus = PaymentStatus.Refunded, Total = 900, CreatedAtUtc = Utc(2026, 12, 3) };
        refunded.PaymentTransactions.Add(new() { PaymentStatus = PaymentStatus.Paid, Amount = 900, CompletedAtUtc = Utc(2026, 12, 3) });

        var guest = new Order
        {
            OrderNumber = "NO23-4", DeliveryFullName = "Misafir Müşteri", GuestEmail = "misafir@test.local", IsManualPayment = true,
            PaymentMethod = PaymentMethod.Cash, Status = OrderStatus.Confirmed, Total = 200, CreatedAtUtc = Utc(2026, 12, 8),
            Items = [new() { ItemType = CartItemType.ShopProduct, ProductName = "Matara", Quantity = 1, UnitPrice = 200, LineTotal = 200 }]
        };
        guest.PaymentInstallments.Add(new() { Number = 1, Amount = 200, DueDate = new(2026, 12, 8) });

        db.Orders.AddRange(plan, cart, refunded, guest);
        db.Expenses.AddRange(
            new Expense { Date = new(2026, 12, 1), Category = ExpenseCategory.Rent, Amount = 500 },
            new Expense { Date = new(2026, 12, 9), Category = ExpenseCategory.Utilities, Amount = 100 },
            new Expense { Date = new(2026, 11, 22), Category = ExpenseCategory.Other, Amount = 50 });
        await db.SaveChangesAsync();
    }

    private static DateTime Utc(int year, int month, int day) => new(year, month, day, 9, 0, 0, DateTimeKind.Utc);

    private static MemberProfile Member(string login, string firstName, string lastName) => new()
    {
        ApplicationUser = new ApplicationUser { UserName = $"{login}@test.local", Email = $"{login}@test.local", FirstName = firstName, LastName = lastName },
        MembershipPackage = new MembershipPackage { Code = MembershipPackageCode.Pro, Name = "Pro", Audience = "Test", Description = "Test" }
    };

    private static ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
