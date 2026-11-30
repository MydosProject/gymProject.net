using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Enums;
using NO23.Web.Extensions;

namespace NO23.Web.Services;

// Period reports for the admin payment pages: collections, expenses, sales and new customers for a
// week / month / last months / year, compared with the period just before it. Money follows the same
// rules as PaymentTracking (collections on the day they were received, refunds left out). All days are
// club days (Istanbul) and ranges include both ends.
public static class PaymentReports
{
    public const string DefaultPeriod = "month";

    public static readonly IReadOnlyList<(string Key, string Label)> Periods =
    [
        ("week", "Bu hafta"),
        ("month", "Bu ay"),
        ("last-month", "Geçen ay"),
        ("3m", "Son 3 ay"),
        ("6m", "Son 6 ay"),
        ("year", "Bu yıl"),
        ("custom", "Özel aralık")
    ];

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private const int MaxCustomDays = 366 * 3;

    public static ReportWindow Resolve(string? period, DateOnly? from, DateOnly? to, DateOnly today)
    {
        var key = Periods.Any(item => item.Key == period) ? period! : DefaultPeriod;
        if (key == "custom" && (from is null || to is null)) key = DefaultPeriod;
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        switch (key)
        {
            case "week":
            {
                var start = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
                return new(key, "Bu hafta", new(start, today), new(start.AddDays(-7), today.AddDays(-7)));
            }
            case "last-month":
            {
                var start = monthStart.AddMonths(-1);
                return new(key, "Geçen ay", new(start, monthStart.AddDays(-1)), new(start.AddMonths(-1), start.AddDays(-1)));
            }
            case "3m":
            case "6m":
            {
                var months = key == "3m" ? 3 : 6;
                var start = today.AddMonths(-months).AddDays(1);
                return new(key, $"Son {months} ay", new(start, today), new(start.AddMonths(-months), start.AddDays(-1)));
            }
            case "year":
            {
                var start = new DateOnly(today.Year, 1, 1);
                return new(key, "Bu yıl", new(start, today), new(start.AddYears(-1), today.AddYears(-1)));
            }
            case "custom":
            {
                var (start, end) = from!.Value <= to!.Value ? (from.Value, to.Value) : (to.Value, from.Value);
                if (end.DayNumber - start.DayNumber >= MaxCustomDays) start = end.AddDays(-(MaxCustomDays - 1));
                var range = new ReportRange(start, end);
                return new(key, "Özel aralık", range,
                    new(start.AddDays(-range.Days), start.AddDays(-1)));
            }
            default:
            {
                var previousStart = monthStart.AddMonths(-1);
                var previousEnd = previousStart.AddDays(Math.Min(today.Day, DateTime.DaysInMonth(previousStart.Year, previousStart.Month)) - 1);
                return new(DefaultPeriod, "Bu ay", new(monthStart, today), new(previousStart, previousEnd));
            }
        }
    }

    public static async Task<PaymentReport> BuildAsync(ApplicationDbContext db, ReportWindow window)
    {
        var orders = await PaymentTracking.LoadOrdersAsync(db);
        var earliest = window.Previous.Start < window.Range.Start ? window.Previous.Start : window.Range.Start;
        var latest = window.Previous.End > window.Range.End ? window.Previous.End : window.Range.End;
        var expenses = await db.Expenses.AsNoTracking()
            .Where(expense => expense.Date >= earliest && expense.Date <= latest)
            .Select(expense => new { expense.Date, expense.Category, expense.Amount })
            .ToListAsync();

        // Every receipt, split over what was sold on its order.
        var receipts = orders.SelectMany(order => order.Payment.Receipts.Select(receipt => (Order: order, receipt.Date, receipt.Amount))).ToList();
        var firstPurchase = orders.Where(order => order.IsValidSale)
            .GroupBy(order => order.CustomerKey)
            .ToDictionary(group => group.Key, group => group.Min(order => order.CreatedDay));

        ReportTotals Totals(ReportRange range)
        {
            var collected = receipts.Where(receipt => range.Contains(receipt.Date)).ToList();
            var sales = orders.Where(order => order.IsValidSale && range.Contains(order.CreatedDay)).ToList();
            var due = orders.Where(order => order.IsOpenPlan)
                .SelectMany(order => order.Payment.Installments)
                .Where(installment => range.Contains(installment.DueDate))
                .ToList();
            return new ReportTotals(
                collected.Sum(receipt => receipt.Amount),
                collected.Count,
                expenses.Where(expense => range.Contains(expense.Date)).Sum(expense => expense.Amount),
                sales.Sum(order => order.Payment.Total),
                sales.Count,
                firstPurchase.Values.Count(range.Contains),
                due.Sum(installment => installment.Amount),
                due.Where(installment => installment.PaidOn.HasValue).Sum(installment => installment.Amount));
        }

        var inRange = receipts.Where(receipt => window.Range.Contains(receipt.Date)).ToList();
        var byCategory = inRange
            .SelectMany(receipt => Split(receipt.Order).Select(share => (share.Label, Amount: receipt.Amount * share.Weight)))
            .GroupBy(item => item.Label)
            .Select(group => (group.Key, Math.Round(group.Sum(item => item.Amount), 2)));
        var byMethod = inRange
            .GroupBy(receipt => receipt.Order.Payment.Method)
            .Select(group => (group.Key.GetDisplayName(), group.Sum(receipt => receipt.Amount)));
        var expenseShares = expenses.Where(expense => window.Range.Contains(expense.Date))
            .GroupBy(expense => expense.Category)
            .Select(group => (group.Key.GetDisplayName(), group.Sum(expense => expense.Amount)));
        var topCustomers = inRange
            .GroupBy(receipt => receipt.Order.CustomerKey)
            .Select(group => new TopCustomerRow(group.First().Order.CustomerName, group.First().Order.MemberId,
                group.Sum(receipt => receipt.Amount), group.Count()))
            .OrderByDescending(row => row.Collected).ThenBy(row => row.Name, StringComparer.Create(Turkish, true))
            .Take(10)
            .ToList();

        var unit = window.Range.Days <= 31 ? BucketUnit.Day : window.Range.Days <= 186 ? BucketUnit.Week : BucketUnit.Month;
        var buckets = Buckets(window.Range, unit)
            .Select(range => new ReportBucket(
                ShortLabel(range, unit),
                LongLabel(range, unit),
                range.Start,
                inRange.Where(receipt => range.Contains(receipt.Date)).Sum(receipt => receipt.Amount),
                expenses.Where(expense => range.Contains(expense.Date)).Sum(expense => expense.Amount)))
            .ToList();

        return new PaymentReport
        {
            Window = window,
            Unit = unit,
            Current = Totals(window.Range),
            Prior = Totals(window.Previous),
            Buckets = buckets,
            ByCategory = Shares(byCategory),
            ByMethod = Shares(byMethod),
            ExpensesByCategory = Shares(expenseShares),
            TopCustomers = topCustomers
        };
    }

    // What an order sold, as weights adding up to 1. Package orders follow the package's category;
    // carts are split by line totals so a mixed Kitchen + Shop order is shared fairly.
    internal static IReadOnlyList<(string Label, decimal Weight)> Split(PaymentTracking.TrackedOrder order)
    {
        if (order.Type is OrderType.ServicePackagePurchase or OrderType.MembershipRenewal)
            return [(order.PackageCategory switch
            {
                ServicePackageCategory.PersonalTraining => "Birebir ders",
                ServicePackageCategory.GroupClasses => "Grup dersleri",
                ServicePackageCategory.KidsClub => "Kids Club",
                _ => "Üyelik"
            }, 1m)];
        if (order.Type == OrderType.KitchenSubscription) return [("Kitchen aboneliği", 1m)];

        var lines = order.Items.Where(line => line.LineTotal > 0).ToList();
        var total = lines.Sum(line => line.LineTotal);
        if (total <= 0) return [("Diğer", 1m)];
        return lines
            .GroupBy(line => line.Type switch
            {
                CartItemType.KitchenMenuItem => "Kitchen menü",
                CartItemType.ShopProduct => "Shop",
                CartItemType.KitchenSubscriptionPackage => "Kitchen aboneliği",
                CartItemType.MembershipPackage => "Üyelik",
                _ => "Diğer"
            })
            .Select(group => (group.Key, group.Sum(line => line.LineTotal) / total))
            .ToList();
    }

    private static IReadOnlyList<ReportShare> Shares(IEnumerable<(string Label, decimal Amount)> rows)
    {
        var list = rows.Where(row => row.Amount > 0).ToList();
        var total = list.Sum(row => row.Amount);
        return list
            .OrderByDescending(row => row.Amount).ThenBy(row => row.Label, StringComparer.Create(Turkish, true))
            .Select(row => new ReportShare(row.Label, row.Amount, total == 0 ? 0 : row.Amount / total))
            .ToList();
    }

    private static IEnumerable<ReportRange> Buckets(ReportRange range, BucketUnit unit)
    {
        var start = range.Start;
        while (start <= range.End)
        {
            var next = unit switch
            {
                BucketUnit.Day => start.AddDays(1),
                BucketUnit.Week => start.AddDays(7 - ((int)start.DayOfWeek + 6) % 7),
                _ => new DateOnly(start.Year, start.Month, 1).AddMonths(1)
            };
            var end = next.AddDays(-1) < range.End ? next.AddDays(-1) : range.End;
            yield return new ReportRange(start, end);
            start = next;
        }
    }

    private static string ShortLabel(ReportRange range, BucketUnit unit) => unit switch
    {
        BucketUnit.Month => range.Start.ToString("MMM yy", Turkish),
        _ => range.Start.ToString("dd MMM", Turkish)
    };

    private static string LongLabel(ReportRange range, BucketUnit unit) => unit switch
    {
        BucketUnit.Day => range.Start.ToString("d MMMM yyyy, dddd", Turkish),
        BucketUnit.Week => $"{range.Start.ToString("d MMM", Turkish)} – {range.End.ToString("d MMM yyyy", Turkish)}",
        _ => Turkish.TextInfo.ToTitleCase(range.Start.ToString("MMMM yyyy", Turkish)) +
            (range.Start.Day != 1 || range.End.AddDays(1).Day != 1 ? $" ({range.Start:dd.MM}–{range.End:dd.MM})" : string.Empty)
    };
}

public sealed record ReportRange(DateOnly Start, DateOnly End)
{
    public int Days => End.DayNumber - Start.DayNumber + 1;
    public bool Contains(DateOnly day) => day >= Start && day <= End;
}

public sealed record ReportWindow(string Key, string Label, ReportRange Range, ReportRange Previous);

public enum BucketUnit
{
    Day,
    Week,
    Month
}

public sealed record ReportTotals(
    decimal Collected,
    int ReceiptCount,
    decimal Expenses,
    decimal Sales,
    int SalesCount,
    int NewCustomers,
    decimal DueAmount,
    decimal DueCollected)
{
    public decimal Net => Collected - Expenses;
    public decimal? CollectionRate => DueAmount == 0 ? null : DueCollected / DueAmount;
}

public sealed record ReportBucket(string Label, string LongLabel, DateOnly Start, decimal Collected, decimal Expenses)
{
    public decimal Net => Collected - Expenses;
}

public sealed record ReportShare(string Label, decimal Amount, decimal Share);

public sealed record TopCustomerRow(string Name, int? MemberId, decimal Collected, int ReceiptCount);

public sealed class PaymentReport
{
    public required ReportWindow Window { get; init; }
    public BucketUnit Unit { get; init; }
    public required ReportTotals Current { get; init; }
    public required ReportTotals Prior { get; init; }
    public IReadOnlyList<ReportBucket> Buckets { get; init; } = [];
    public IReadOnlyList<ReportShare> ByCategory { get; init; } = [];
    public IReadOnlyList<ReportShare> ByMethod { get; init; } = [];
    public IReadOnlyList<ReportShare> ExpensesByCategory { get; init; } = [];
    public IReadOnlyList<TopCustomerRow> TopCustomers { get; init; } = [];
}
