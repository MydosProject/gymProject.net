using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Enums;

namespace NO23.Web.Services;

// Cash / bank-transfer Shop and Kitchen orders take stock when they are placed. If nothing is
// collected, the order is cancelled once it is UnpaidDays old and its delivery day has passed, and
// the stock goes back on sale. Card checkouts expire on their own (IyzicoPendingPaymentService).
public static class UnpaidOrderExpiry
{
    public const int UnpaidDays = 3;

    public static async Task<int> ExpireAsync(ApplicationDbContext db, DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        var createdBefore = nowUtc.AddDays(-UnpaidDays);
        var today = DateOnly.FromDateTime(ClubTime.ToLocal(nowUtc));
        var orders = await db.Orders
            .Include(order => order.Items).ThenInclude(item => item.ShopProduct)
            .Include(order => order.Items).ThenInclude(item => item.ShopProductVariant)
            .Where(order => order.Type == OrderType.OneTime && order.IsManualPayment &&
                order.Status == OrderStatus.Pending && order.PaymentStatus == PaymentStatus.Pending &&
                order.CreatedAtUtc < createdBefore &&
                (order.DeliveryDate == null || order.DeliveryDate < today) &&
                !order.PaymentInstallments.Any(installment => installment.PaidOn != null))
            .ToListAsync(cancellationToken);

        foreach (var order in orders)
        {
            order.Status = OrderStatus.Cancelled;
            order.PaymentStatus = PaymentStatus.Expired;
            order.Notes = string.IsNullOrWhiteSpace(order.Notes)
                ? $"Ödeme {UnpaidDays} gün içinde alınmadığı için otomatik iptal edildi."
                : $"{order.Notes} · Ödeme {UnpaidDays} gün içinde alınmadığı için otomatik iptal edildi.";
            OrderWorkflowService.RestoreShopProductStockOnce(order);
        }

        if (orders.Count > 0) await db.SaveChangesAsync(cancellationToken);
        return orders.Count;
    }
}
