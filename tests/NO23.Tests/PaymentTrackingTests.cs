using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Areas.Admin.Controllers;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Services;
using NO23.Web.ViewModels.Admin;

namespace NO23.Tests;

// Admin payment tracking page: collections, installments due, expenses and monthly profit / loss.
public class PaymentTrackingTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);
    private static readonly DateOnly December = new(2026, 12, 1);

    [Fact]
    public async Task Report_CountsCollectionsDueInstallmentsAndExpenses()
    {
        await using var db = Db();
        await SeedAsync(db);

        var report = await PaymentTracking.BuildAsync(db, Today, December.AddDays(20));

        Assert.Equal(December, report.Month);
        // Card payment completed 30 Nov 22:30 UTC = 1 Dec 01:30 in Istanbul, so it belongs to December.
        Assert.Equal((500m, 1, 1200m, -700m), (report.Current.Collected, report.Current.ReceiptCount, report.Current.Expenses, report.Current.Net));
        var november = report.Trend[^2];
        Assert.Equal((new DateOnly(2026, 11, 1), 1000m, 100m, 900m), (november.Month, november.Collected, november.Expenses, november.Net));
        Assert.Equal(PaymentTracking.TrendMonths, report.Trend.Count);

        Assert.Equal((1300m, 0m, 1300m), (report.MonthDue, report.MonthDueCollected, report.MonthDueRemaining));
        Assert.Equal((1000m, 1, 1), (report.OverdueAmount, report.OverdueCount, report.OverdueCustomers));
        Assert.Equal((1300m, 2), (report.UpcomingAmount, report.UpcomingCount));
        Assert.Equal([("Misafir Müşteri", 2), ("Selin Kaya", 26)], report.Upcoming.Select(row => (row.CustomerName, row.DaysLeft)));
        Assert.Equal(2300m, report.TotalOutstanding);
        Assert.Equal([1200m], report.Expenses.Select(expense => expense.Amount));
    }

    [Fact]
    public async Task Report_ListsEveryCustomerWithTheirBalance_RefundsAndUnpaidCheckoutsLeftOut()
    {
        await using var db = Db();
        var (selinOrder, _) = await SeedAsync(db);

        var customers = (await PaymentTracking.BuildAsync(db, Today, December)).Customers;

        Assert.Equal(["Selin Kaya", "Misafir Müşteri", "Efe Toru"], customers.Select(customer => customer.Name));
        var selin = customers[0];
        Assert.Equal((PaymentCustomerState.Overdue, 3000m, 1000m, 2000m, 1000m, 1), (selin.State, selin.Sold, selin.Collected, selin.Outstanding, selin.OverdueAmount, selin.OverdueCount));
        Assert.Equal((new DateOnly(2027, 1, 5), 1000m, new DateOnly(2026, 11, 5), selinOrder.Id), (selin.NextDueDate, selin.NextDueAmount, selin.LastPaymentDate, selin.CollectOrderId));
        var guest = customers[1];
        Assert.Equal((PaymentCustomerState.DueSoon, (int?)null, "0555 111 2233", 300m), (guest.State, guest.MemberId, guest.Phone, guest.Outstanding));
        var efe = customers[2];
        // The refunded 700 ₺ order and the abandoned 900 ₺ checkout are not part of Efe's balance.
        Assert.Equal((PaymentCustomerState.Settled, 1, 500m, 500m, 0m, (int?)null), (efe.State, efe.OrderCount, efe.Sold, efe.Collected, efe.Outstanding, efe.CollectOrderId));
    }

    [Fact]
    public async Task CustomerFilterAndSearch_NarrowTheList()
    {
        await using var db = Db();
        await SeedAsync(db);
        var report = await PaymentTracking.BuildAsync(db, Today, December);

        Assert.Equal(["Selin Kaya"], Page(report, "overdue").VisibleCustomers.Select(customer => customer.Name));
        Assert.Equal(["Efe Toru"], Page(report, "settled").VisibleCustomers.Select(customer => customer.Name));
        Assert.Equal(["Misafir Müşteri"], Page(report, "all", "111 22").VisibleCustomers.Select(customer => customer.Name));
        Assert.Equal(["Selin Kaya"], Page(report, "all", "selin").VisibleCustomers.Select(customer => customer.Name));
        Assert.Equal(1, Page(report, "all").CountFor(PaymentCustomerState.DueSoon));
    }

    [Fact]
    public void ExpenseValidation_RejectsFutureDatesAndBadAmounts()
    {
        ExpenseInputViewModel Input(DateOnly date, decimal? amount) => new() { Date = date, Category = ExpenseCategory.Rent, Amount = amount };

        Assert.Empty(PaymentTracking.ValidateExpense(Input(Today, 1500.50m), Today));
        Assert.Contains("Gider tarihi bugünden ileri olamaz.", PaymentTracking.ValidateExpense(Input(Today.AddDays(1), 100), Today));
        Assert.NotEmpty(PaymentTracking.ValidateExpense(Input(Today, 0), Today));
        Assert.NotEmpty(PaymentTracking.ValidateExpense(Input(Today, null), Today));
        Assert.NotEmpty(PaymentTracking.ValidateExpense(Input(Today, 10.555m), Today));
        Assert.NotEmpty(PaymentTracking.ValidateExpense(new ExpenseInputViewModel { Date = Today, Amount = 5, Category = (ExpenseCategory)42 }, Today));
    }

    [Fact]
    public async Task AdminCanAddAndDeleteExpenses()
    {
        await using var db = Db();
        var controller = Controller(db);
        var today = DateOnly.FromDateTime(ClubTime.Today);

        var added = await controller.AddExpense(new ExpenseInputViewModel
        {
            Date = today, Category = ExpenseCategory.Utilities, Amount = 845.20m, Description = "  Elektrik faturası  "
        });

        var redirect = Assert.IsType<RedirectToActionResult>(added);
        Assert.Equal(today.ToString("yyyy-MM"), redirect.RouteValues!["month"]);
        var expense = await db.Expenses.SingleAsync();
        Assert.Equal((ExpenseCategory.Utilities, 845.20m, "Elektrik faturası", "admin-1"), (expense.Category, expense.Amount, expense.Description, expense.CreatedByUserId));

        var refused = await controller.AddExpense(new ExpenseInputViewModel { Date = today.AddDays(2), Category = ExpenseCategory.Rent, Amount = 100 });
        var view = Assert.IsType<ViewResult>(refused);
        Assert.Equal("Index", view.ViewName);
        Assert.Contains("Gider tarihi bugünden ileri olamaz.", Assert.IsType<List<string>>(view.ViewData["ExpenseErrors"]));
        Assert.Single(db.Expenses);

        Assert.IsType<RedirectToActionResult>(await controller.DeleteExpense(expense.Id, today.ToString("yyyy-MM")));
        Assert.Empty(db.Expenses);
    }

    private static async Task<(Order Selin, Order Guest)> SeedAsync(ApplicationDbContext db)
    {
        var selin = Member("selin", "Selin", "Kaya");
        var efe = Member("efe", "Efe", "Toru");

        var plan = new Order { OrderNumber = "NO23-PK-1", MemberProfile = selin, IsManualPayment = true, Status = OrderStatus.Confirmed, Total = 3000 };
        plan.PaymentInstallments.Add(new() { Number = 1, Amount = 1000, DueDate = new(2026, 11, 5), PaidOn = new(2026, 11, 5) });
        plan.PaymentInstallments.Add(new() { Number = 2, Amount = 1000, DueDate = new(2026, 12, 5) });
        plan.PaymentInstallments.Add(new() { Number = 3, Amount = 1000, DueDate = new(2027, 1, 5) });

        var card = new Order { OrderNumber = "NO23-2", MemberProfile = efe, Status = OrderStatus.Delivered, PaymentStatus = PaymentStatus.Paid, Total = 500 };
        card.PaymentTransactions.Add(new() { PaymentStatus = PaymentStatus.Paid, Amount = 500, CompletedAtUtc = new DateTime(2026, 11, 30, 22, 30, 0, DateTimeKind.Utc) });
        var refunded = new Order { OrderNumber = "NO23-3", MemberProfile = efe, Status = OrderStatus.Cancelled, PaymentStatus = PaymentStatus.Refunded, Total = 700 };
        refunded.PaymentTransactions.Add(new() { PaymentStatus = PaymentStatus.Paid, Amount = 700, CompletedAtUtc = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc) });
        var abandoned = new Order { OrderNumber = "NO23-4", MemberProfile = efe, PaymentStatus = PaymentStatus.Pending, Total = 900 };

        var guest = new Order
        {
            OrderNumber = "NO23-5", GuestEmail = "misafir@test.local", DeliveryFullName = "Misafir Müşteri", DeliveryPhoneNumber = "0555 111 2233",
            IsManualPayment = true, PaymentMethod = PaymentMethod.Cash, Status = OrderStatus.Confirmed, Total = 300
        };
        guest.PaymentInstallments.Add(new() { Number = 1, Amount = 300, DueDate = new(2026, 12, 12) });

        db.Orders.AddRange(plan, card, refunded, abandoned, guest);
        db.Expenses.AddRange(
            new Expense { Date = new(2026, 12, 1), Category = ExpenseCategory.Rent, Amount = 1200 },
            new Expense { Date = new(2026, 11, 15), Category = ExpenseCategory.Other, Amount = 100 },
            new Expense { Date = new(2026, 5, 1), Category = ExpenseCategory.Other, Amount = 999 });
        await db.SaveChangesAsync();
        return (plan, guest);
    }

    private static PaymentTrackingViewModel Page(PaymentTrackingReport report, string filter, string? search = null) =>
        new() { Report = report, Filter = filter, Search = search };

    private static PaymentTrackingController Controller(ApplicationDbContext db)
    {
        var controller = new PaymentTrackingController(db);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "admin-1")], "test"))
            }
        };
        controller.TempData = new TempDataDictionary(controller.HttpContext, new MemoryTempData());
        return controller;
    }

    private static MemberProfile Member(string login, string firstName, string lastName) => new()
    {
        ApplicationUser = new ApplicationUser { UserName = $"{login}@test.local", Email = $"{login}@test.local", FirstName = firstName, LastName = lastName },
        MembershipPackage = new MembershipPackage { Code = MembershipPackageCode.Pro, Name = "Pro", Audience = "Test", Description = "Test" }
    };

    private static ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private sealed class MemoryTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
