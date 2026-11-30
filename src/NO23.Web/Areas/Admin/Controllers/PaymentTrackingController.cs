using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NO23.Web.Data;
using NO23.Web.Data.Seed;
using NO23.Web.Domain.Entities;
using NO23.Web.Services;
using NO23.Web.ViewModels.Admin;

namespace NO23.Web.Areas.Admin.Controllers;

// Collections, installments due, overdue payments, expenses and monthly profit / loss in one place.
[Area("Admin")]
[Authorize(Roles = ApplicationRoles.Admin)]
public class PaymentTrackingController(ApplicationDbContext dbContext) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(string? month, string? filter, string? q)
    {
        var today = Today();
        var selected = ParseMonth(month) ?? PaymentTracking.MonthStart(today);
        return View(await BuildPageAsync(today, selected, filter, q, new ExpenseInputViewModel { Date = DefaultExpenseDate(selected, today) }));
    }

    // Week / month / last months / year reports with a comparison to the period before.
    [HttpGet]
    public async Task<IActionResult> Reports(string? period, DateOnly? from, DateOnly? to)
    {
        var window = PaymentReports.Resolve(period, from, to, Today());
        return View(await PaymentReports.BuildAsync(dbContext, window));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddExpense([Bind(Prefix = "NewExpense")] ExpenseInputViewModel input)
    {
        var today = Today();
        var errors = PaymentTracking.ValidateExpense(input, today);
        if (!ModelState.IsValid && errors.Count == 0) errors.Add("Gider bilgilerini kontrol edin.");
        var month = PaymentTracking.MonthStart(errors.Count == 0 ? input.Date : today);
        if (errors.Count > 0)
        {
            ViewData["ExpenseErrors"] = errors;
            return View(nameof(Index), await BuildPageAsync(today, month, null, null, input));
        }

        dbContext.Expenses.Add(new Expense
        {
            Date = input.Date,
            Category = input.Category,
            Amount = input.Amount!.Value,
            Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim(),
            CreatedByUserId = User.FindFirstValue(ClaimTypes.NameIdentifier)
        });
        await dbContext.SaveChangesAsync();
        TempData["SuccessMessage"] = "Gider kaydedildi.";
        return RedirectToAction(nameof(Index), null, new { month = month.ToString("yyyy-MM", CultureInfo.InvariantCulture) }, "giderler");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteExpense(int id, string? month)
    {
        var expense = await dbContext.Expenses.FindAsync(id);
        if (expense is not null)
        {
            dbContext.Expenses.Remove(expense);
            await dbContext.SaveChangesAsync();
            TempData["SuccessMessage"] = "Gider silindi.";
        }
        return RedirectToAction(nameof(Index), null, new { month }, "giderler");
    }

    private async Task<PaymentTrackingViewModel> BuildPageAsync(DateOnly today, DateOnly month, string? filter, string? q,
        ExpenseInputViewModel newExpense) => new()
    {
        Report = await PaymentTracking.BuildAsync(dbContext, today, month),
        Filter = PaymentTrackingViewModel.Filters.Any(item => item.Key == filter) ? filter! : PaymentTrackingViewModel.AllCustomers,
        Search = q,
        NewExpense = newExpense
    };

    private static DateOnly Today() => DateOnly.FromDateTime(ClubTime.Today);

    private static DateOnly DefaultExpenseDate(DateOnly month, DateOnly today) =>
        month == PaymentTracking.MonthStart(today) || month > today ? today : month.AddMonths(1).AddDays(-1);

    private static DateOnly? ParseMonth(string? value) =>
        DateOnly.TryParseExact(value + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month) &&
        month.Year is >= 2000 and <= 2100 ? month : null;
}
