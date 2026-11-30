using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.ViewModels.Admin;

namespace NO23.Web.Services;

// Figures for the admin payment tracking page. Collections follow the member payment history rules:
// a manual plan counts each installment on the day it was collected, a card payment counts on the day
// it completed, and refunded orders count as never collected. Installments are tracked on the same
// plans as OverdueInstallments (manual, not cancelled, not refunded). Days are club days (Istanbul).
// Profit and loss is collections minus the expenses the admin has entered.
public static class PaymentTracking
{
    public const int DueSoonDays = 7;
    public const int UpcomingDays = 30;
    public const int TrendMonths = 6;

    public static DateOnly MonthStart(DateOnly day) => new(day.Year, day.Month, 1);

    public static async Task<PaymentTrackingReport> BuildAsync(ApplicationDbContext db, DateOnly today, DateOnly month)
    {
        month = MonthStart(month);
        var nextMonth = month.AddMonths(1);
        var trendStart = month.AddMonths(-(TrendMonths - 1));
        var orders = await LoadOrdersAsync(db);
        var expenses = await db.Expenses.AsNoTracking()
            .Where(item => item.Date >= trendStart && item.Date < nextMonth)
            .ToListAsync();

        var receipts = orders.SelectMany(order => order.Payment.Receipts).ToList();
        var planInstallments = orders.Where(order => order.IsOpenPlan)
            .SelectMany(order => order.Payment.Installments.Select(installment => (Order: order, Installment: installment)))
            .ToList();
        var unpaid = planInstallments.Where(row => !row.Installment.PaidOn.HasValue).ToList();
        var overdue = unpaid.Where(row => row.Installment.DueDate < today).ToList();
        var upcomingEnd = today.AddDays(UpcomingDays);
        var upcoming = unpaid
            .Where(row => row.Installment.DueDate >= today && row.Installment.DueDate <= upcomingEnd)
            .OrderBy(row => row.Installment.DueDate).ThenBy(row => row.Order.CustomerName)
            .Select(row => new UpcomingInstallmentRow(row.Order.Id, row.Order.OrderNumber, row.Order.MemberId,
                row.Order.CustomerName, row.Order.Phone, row.Order.Description, row.Installment.Number,
                row.Order.Payment.Installments.Count, row.Installment.Amount, row.Installment.DueDate,
                row.Installment.DueDate.DayNumber - today.DayNumber))
            .ToList();
        var dueThisMonth = planInstallments
            .Where(row => row.Installment.DueDate >= month && row.Installment.DueDate < nextMonth)
            .Select(row => row.Installment)
            .ToList();

        var trend = Enumerable.Range(0, TrendMonths)
            .Select(offset => trendStart.AddMonths(offset))
            .Select(start =>
            {
                var end = start.AddMonths(1);
                var collected = receipts.Where(receipt => receipt.Date >= start && receipt.Date < end).ToList();
                var spent = expenses.Where(expense => expense.Date >= start && expense.Date < end).ToList();
                return new MonthlyResultRow(start, collected.Sum(receipt => receipt.Amount), collected.Count,
                    spent.Sum(expense => expense.Amount));
            })
            .ToList();

        var customers = orders.Where(order => order.IsValidSale)
            .GroupBy(order => order.CustomerKey)
            .Select(group => Customer(group.ToList(), today))
            .OrderBy(customer => customer.State)
            .ThenByDescending(customer => customer.OverdueAmount)
            .ThenBy(customer => customer.NextDueDate ?? DateOnly.MaxValue)
            .ThenBy(customer => customer.Name, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("tr-TR"), true))
            .ToList();

        return new PaymentTrackingReport
        {
            Today = today,
            Month = month,
            Trend = trend,
            MonthDue = dueThisMonth.Sum(installment => installment.Amount),
            MonthDueCollected = dueThisMonth.Where(installment => installment.PaidOn.HasValue).Sum(installment => installment.Amount),
            OverdueAmount = overdue.Sum(row => row.Installment.Amount),
            OverdueCount = overdue.Count,
            OverdueCustomers = overdue.Select(row => row.Order.CustomerKey).Distinct().Count(),
            UpcomingAmount = upcoming.Sum(row => row.Amount),
            UpcomingCount = upcoming.Count,
            TotalOutstanding = customers.Sum(customer => customer.Outstanding),
            Customers = customers,
            Upcoming = upcoming,
            Expenses = expenses.Where(expense => expense.Date >= month)
                .OrderByDescending(expense => expense.Date).ThenByDescending(expense => expense.Id)
                .ToList()
        };
    }

    public static List<string> ValidateExpense(ExpenseInputViewModel input, DateOnly today)
    {
        var errors = new List<string>();
        if (!Enum.IsDefined(input.Category))
            errors.Add("Geçerli bir gider kategorisi seçin.");
        if (input.Amount is null or <= 0 or > 99999999.99m || decimal.Round(input.Amount.Value, 2) != input.Amount)
            errors.Add("Tutar sıfırdan büyük olmalı ve en fazla iki ondalık içermelidir.");
        if (input.Date > today || input.Date < today.AddYears(-10))
            errors.Add("Gider tarihi bugünden ileri olamaz.");
        if (input.Description?.Trim().Length > 300)
            errors.Add("Açıklama en fazla 300 karakter olabilir.");
        return errors;
    }

    private static PaymentCustomerRow Customer(List<TrackedOrder> orders, DateOnly today)
    {
        var first = orders[0];
        var unpaid = orders.Where(order => order.IsOpenPlan)
            .SelectMany(order => order.Payment.Installments
                .Where(installment => !installment.PaidOn.HasValue)
                .Select(installment => (Order: order, Installment: installment)))
            .OrderBy(row => row.Installment.DueDate)
            .ToList();
        var late = unpaid.Where(row => row.Installment.DueDate < today).ToList();
        var next = unpaid.FirstOrDefault(row => row.Installment.DueDate >= today);
        var outstanding = orders.Sum(order => order.Payment.Outstanding);
        var state = late.Count > 0 ? PaymentCustomerState.Overdue
            : next.Order is not null && next.Installment.DueDate <= today.AddDays(DueSoonDays) ? PaymentCustomerState.DueSoon
            : outstanding > 0 ? PaymentCustomerState.Open
            : PaymentCustomerState.Settled;
        var lastReceipt = orders.SelectMany(order => order.Payment.Receipts)
            .Select(receipt => (DateOnly?)receipt.Date).Max();

        return new PaymentCustomerRow(
            first.CustomerKey,
            first.MemberId,
            first.CustomerName,
            first.Phone,
            orders.Count,
            orders.Sum(order => order.Payment.Total),
            orders.Sum(order => order.Payment.Collected),
            outstanding,
            late.Sum(row => row.Installment.Amount),
            late.Count,
            next.Order is null ? null : next.Installment.DueDate,
            next.Order is null ? 0 : next.Installment.Amount,
            lastReceipt,
            unpaid.Count > 0 ? unpaid[0].Order.Id : null,
            state);
    }

    internal static async Task<List<TrackedOrder>> LoadOrdersAsync(ApplicationDbContext db)
    {
        // Online checkouts that were never paid are not money owed, so only manual plans and paid or
        // refunded card payments are tracked.
        var rows = await db.Orders.AsNoTracking()
            .Where(order => order.IsManualPayment ||
                order.PaymentStatus == PaymentStatus.Paid || order.PaymentStatus == PaymentStatus.Refunded)
            .Select(order => new
            {
                order.Id,
                order.OrderNumber,
                order.IsManualPayment,
                order.MemberProfileId,
                MemberFirstName = order.MemberProfile != null ? order.MemberProfile.ApplicationUser.FirstName : null,
                MemberLastName = order.MemberProfile != null ? order.MemberProfile.ApplicationUser.LastName : null,
                MemberPhone = order.MemberProfile != null ? order.MemberProfile.ApplicationUser.PhoneNumber : null,
                order.GuestEmail,
                order.DeliveryFullName,
                order.DeliveryPhoneNumber,
                Description = order.Items.OrderBy(item => item.Id).Select(item => item.ProductName).FirstOrDefault(),
                order.Type,
                PackageCategory = order.ServicePackageVariant != null
                    ? (ServicePackageCategory?)order.ServicePackageVariant.ServicePackage.Category : null,
                Items = order.Items.Select(item => new OrderLine(item.ItemType, item.LineTotal)).ToList(),
                order.Total,
                order.PaymentMethod,
                order.Status,
                order.PaymentStatus,
                order.CreatedAtUtc,
                order.UpdatedAtUtc,
                OnlinePaidAtUtc = order.PaymentTransactions
                    .Where(payment => payment.PaymentStatus == PaymentStatus.Paid && payment.CompletedAtUtc.HasValue)
                    .OrderByDescending(payment => payment.CompletedAtUtc)
                    .Select(payment => payment.CompletedAtUtc)
                    .FirstOrDefault(),
                Installments = order.PaymentInstallments.OrderBy(installment => installment.Number)
                    .Select(installment => new MemberReceiptViewModel(installment.Number, installment.Amount,
                        installment.DueDate, installment.PaidOn, installment.PaymentReference))
                    .ToList()
            })
            .AsSplitQuery()
            .ToListAsync();

        return rows.Select(row =>
        {
            var name = FirstNonEmpty($"{row.MemberFirstName} {row.MemberLastName}", row.DeliveryFullName, row.GuestEmail, "İsimsiz kayıt");
            var phone = FirstNonEmpty(row.MemberPhone, row.DeliveryPhoneNumber, "—");
            var key = row.MemberProfileId is { } memberId
                ? $"member:{memberId}"
                : "guest:" + FirstNonEmpty(row.GuestEmail, row.DeliveryPhoneNumber, row.DeliveryFullName, row.OrderNumber).ToLowerInvariant();
            var payment = new MemberPaymentOrderViewModel
            {
                Id = row.Id,
                MemberId = row.MemberProfileId ?? 0,
                OrderNumber = row.OrderNumber,
                Description = row.Description ?? "Sipariş",
                Total = row.Total,
                Method = row.PaymentMethod,
                Status = row.Status,
                PaymentStatus = row.PaymentStatus,
                CreatedAtUtc = row.CreatedAtUtc,
                // A card order marked paid by hand has no completed transaction; use the day it was marked.
                OnlinePaidAtUtc = row.OnlinePaidAtUtc ?? (row.Installments.Count == 0 && row.PaymentStatus == PaymentStatus.Paid
                    ? row.UpdatedAtUtc ?? row.CreatedAtUtc : null),
                Installments = row.Installments
            };
            return new TrackedOrder(row.Id, row.OrderNumber, key, row.MemberProfileId, name, phone,
                payment.Description, row.IsManualPayment, payment)
            {
                Type = row.Type,
                PackageCategory = row.PackageCategory,
                Items = row.Items,
                CreatedDay = DateOnly.FromDateTime(ClubTime.ToLocal(row.CreatedAtUtc))
            };
        }).ToList();
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.Select(value => value?.Trim()).First(value => !string.IsNullOrWhiteSpace(value))!;

    internal sealed record OrderLine(CartItemType Type, decimal LineTotal);

    internal sealed record TrackedOrder(
        int Id,
        string OrderNumber,
        string CustomerKey,
        int? MemberId,
        string CustomerName,
        string Phone,
        string Description,
        bool IsManualPayment,
        MemberPaymentOrderViewModel Payment)
    {
        public OrderType Type { get; init; }
        public ServicePackageCategory? PackageCategory { get; init; }
        public IReadOnlyList<OrderLine> Items { get; init; } = [];
        public DateOnly CreatedDay { get; init; }

        // Installments are still owed on this plan (same rule as OverdueInstallments).
        public bool IsOpenPlan => IsManualPayment && Payment.Status != OrderStatus.Cancelled &&
            Payment.PaymentStatus != PaymentStatus.Refunded;

        // The sale still stands, so it counts in the customer's totals.
        public bool IsValidSale => Payment.Status != OrderStatus.Cancelled &&
            Payment.PaymentStatus is not (PaymentStatus.Refunded or PaymentStatus.Failed or PaymentStatus.Expired);
    }
}

public enum PaymentCustomerState
{
    Overdue = 1,
    DueSoon = 2,
    Open = 3,
    Settled = 4
}

public sealed class PaymentTrackingReport
{
    public DateOnly Today { get; init; }
    public DateOnly Month { get; init; }
    public IReadOnlyList<MonthlyResultRow> Trend { get; init; } = [];
    public MonthlyResultRow Current => Trend[^1];
    public decimal MonthDue { get; init; }
    public decimal MonthDueCollected { get; init; }
    public decimal MonthDueRemaining => MonthDue - MonthDueCollected;
    public decimal OverdueAmount { get; init; }
    public int OverdueCount { get; init; }
    public int OverdueCustomers { get; init; }
    public decimal UpcomingAmount { get; init; }
    public int UpcomingCount { get; init; }
    public decimal TotalOutstanding { get; init; }
    public IReadOnlyList<PaymentCustomerRow> Customers { get; init; } = [];
    public IReadOnlyList<UpcomingInstallmentRow> Upcoming { get; init; } = [];
    public IReadOnlyList<Expense> Expenses { get; init; } = [];
}

public sealed record MonthlyResultRow(DateOnly Month, decimal Collected, int ReceiptCount, decimal Expenses)
{
    public decimal Net => Collected - Expenses;
}

public sealed record PaymentCustomerRow(
    string Key,
    int? MemberId,
    string Name,
    string Phone,
    int OrderCount,
    decimal Sold,
    decimal Collected,
    decimal Outstanding,
    decimal OverdueAmount,
    int OverdueCount,
    DateOnly? NextDueDate,
    decimal NextDueAmount,
    DateOnly? LastPaymentDate,
    int? CollectOrderId,
    PaymentCustomerState State);

public sealed record UpcomingInstallmentRow(
    int OrderId,
    string OrderNumber,
    int? MemberId,
    string CustomerName,
    string Phone,
    string Description,
    int Number,
    int InstallmentCount,
    decimal Amount,
    DateOnly DueDate,
    int DaysLeft);
