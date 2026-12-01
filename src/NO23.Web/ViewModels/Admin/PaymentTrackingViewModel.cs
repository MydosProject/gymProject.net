using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using NO23.Web.Infrastructure.Validation;
using NO23.Web.Domain.Enums;
using NO23.Web.Services;

namespace NO23.Web.ViewModels.Admin;

public class PaymentTrackingViewModel
{
    public const string AllCustomers = "all";

    public required PaymentTrackingReport Report { get; init; }
    public string Filter { get; init; } = AllCustomers;
    public string? Search { get; init; }
    public ExpenseInputViewModel NewExpense { get; init; } = new();

    public static readonly IReadOnlyList<(string Key, string Label, PaymentCustomerState? State)> Filters =
    [
        (AllCustomers, "Tümü", null),
        ("overdue", "Gecikmiş", PaymentCustomerState.Overdue),
        ("soon", "Vadesi yaklaşan", PaymentCustomerState.DueSoon),
        ("open", "Taksidi süren", PaymentCustomerState.Open),
        ("settled", "Ödemesi tamam", PaymentCustomerState.Settled)
    ];

    public int CountFor(PaymentCustomerState? state) =>
        state is null ? Report.Customers.Count : Report.Customers.Count(customer => customer.State == state);

    public IReadOnlyList<PaymentCustomerRow> VisibleCustomers
    {
        get
        {
            var state = Filters.FirstOrDefault(item => item.Key == Filter).State;
            var term = Search?.Trim();
            return Report.Customers
                .Where(customer => state is null || customer.State == state)
                .Where(customer => string.IsNullOrEmpty(term) ||
                    customer.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                    (Digits(term).Length >= 3 && Digits(customer.Phone).Contains(Digits(term))))
                .ToList();
        }
    }

    private static string Digits(string value) => new(value.Where(char.IsDigit).ToArray());
}

// One ranked-bar list on the reports page (collections in gold, expenses in blue).
public sealed record ReportBarsViewModel(IReadOnlyList<ReportShare> Rows, bool IsCollection, string EmptyText);

public class ExpenseInputViewModel
{
    [Display(Name = "Tarih")]
    public DateOnly Date { get; set; }

    [Display(Name = "Kategori")]
    public ExpenseCategory Category { get; set; } = ExpenseCategory.Rent;

    [ModelBinder(BinderType = typeof(MoneyAmountModelBinder))]
    [Display(Name = "Tutar (₺)")]
    public decimal? Amount { get; set; }

    [Display(Name = "Açıklama")]
    public string? Description { get; set; }
}
