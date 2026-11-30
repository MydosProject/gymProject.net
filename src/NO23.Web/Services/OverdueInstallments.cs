using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;

namespace NO23.Web.Services;

// An installment is overdue when its due date (club day, Istanbul) has passed and nothing has been
// collected for it, on a manual payment plan that is still valid (not cancelled or refunded).
public static class OverdueInstallments
{
    public static bool IsOverdue(OrderPaymentInstallment installment, DateOnly today) =>
        !installment.PaidOn.HasValue && installment.DueDate < today;

    public static int DaysLate(DateOnly dueDate, DateOnly today) => today.DayNumber - dueDate.DayNumber;

    public static IQueryable<OrderPaymentInstallment> Query(ApplicationDbContext db, DateOnly today) =>
        db.OrderPaymentInstallments.Where(installment =>
            installment.PaidOn == null && installment.DueDate < today &&
            installment.Order.IsManualPayment &&
            installment.Order.Status != OrderStatus.Cancelled &&
            installment.Order.PaymentStatus != PaymentStatus.Refunded);

    public static async Task<(int Count, decimal Amount)> SummaryAsync(ApplicationDbContext db, DateOnly today)
    {
        var amounts = await Query(db, today).AsNoTracking().Select(installment => installment.Amount).ToListAsync();
        return (amounts.Count, amounts.Sum());
    }

    public static async Task<List<OverdueInstallmentRow>> ListAsync(ApplicationDbContext db, DateOnly today)
    {
        var rows = await Query(db, today).AsNoTracking()
            .Select(installment => new
            {
                installment.OrderId,
                installment.Order.OrderNumber,
                installment.Order.MemberProfileId,
                MemberFirstName = installment.Order.MemberProfile != null ? installment.Order.MemberProfile.ApplicationUser.FirstName : null,
                MemberLastName = installment.Order.MemberProfile != null ? installment.Order.MemberProfile.ApplicationUser.LastName : null,
                MemberPhone = installment.Order.MemberProfile != null ? installment.Order.MemberProfile.ApplicationUser.PhoneNumber : null,
                installment.Order.DeliveryFullName,
                installment.Order.DeliveryPhoneNumber,
                installment.Number,
                InstallmentCount = installment.Order.PaymentInstallments.Count,
                installment.Amount,
                installment.DueDate
            })
            .ToListAsync();

        return rows
            .Select(row => new OverdueInstallmentRow(
                row.OrderId,
                row.OrderNumber,
                row.MemberProfileId,
                FirstNonEmpty($"{row.MemberFirstName} {row.MemberLastName}", row.DeliveryFullName, "İsimsiz kayıt"),
                FirstNonEmpty(row.MemberPhone, row.DeliveryPhoneNumber, "—"),
                row.Number,
                row.InstallmentCount,
                row.Amount,
                row.DueDate,
                DaysLate(row.DueDate, today)))
            .OrderByDescending(row => row.DaysLate)
            .ThenBy(row => row.CustomerName)
            .ToList();
    }

    private static string FirstNonEmpty(params string?[] values) =>
        values.Select(value => value?.Trim()).First(value => !string.IsNullOrWhiteSpace(value))!;
}

public sealed record OverdueInstallmentRow(
    int OrderId,
    string OrderNumber,
    int? MemberId,
    string CustomerName,
    string Phone,
    int Number,
    int InstallmentCount,
    decimal Amount,
    DateOnly DueDate,
    int DaysLate);
