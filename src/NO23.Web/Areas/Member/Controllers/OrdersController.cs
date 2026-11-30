using NO23.Web.Extensions;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Data.Seed;
using NO23.Web.ViewModels.Member;

namespace NO23.Web.Areas.Member.Controllers;

[Area("Member")]
[Authorize(Roles = ApplicationRoles.Member)]
public class OrdersController(ApplicationDbContext dbContext) : Controller
{
public async Task<IActionResult> Index(
    string? payment = null)
{
    ViewData["PaymentNotice"] =
        payment?.ToLowerInvariant() switch
        {
            "success" => "success",
            "failed" => "failed",
            "pending" => "pending",
            _ => null
        };

    var userId =
        User.FindFirstValue(
            ClaimTypes.NameIdentifier);

    if (string.IsNullOrWhiteSpace(userId))
    {
        return Challenge();
    }



        var orders = await dbContext.Orders
            .AsNoTracking()
            .Where(order =>
                order.MemberProfileId != null &&
                order.MemberProfile!.ApplicationUserId == userId)
            .OrderByDescending(order => order.CreatedAtUtc)
            .Select(order => new
            {
                order.OrderNumber,
                order.Type,
                order.Status,
                order.PaymentStatus,
                order.PaymentMethod,
                order.IsManualPayment,
                PaymentInstallments = order.PaymentInstallments.OrderBy(item => item.Number)
                    .Select(item => new MemberOrderPaymentInstallmentViewModel
                    {
                        Number = item.Number, Amount = item.Amount, DueDate = item.DueDate, PaidOn = item.PaidOn
                    }).ToList(),
                order.CreatedAtUtc,
                order.DeliveryDate,
                order.DeliveryTimeSlot,
                order.DeliveryMethod,
                order.Total,
                order.DiscountCode,
                order.CampaignDiscountPercent,
                order.DiscountAmount,
                Items = order.Items
                    .OrderBy(item => item.Id)
                    .Select(item => new
                    {
                        item.ProductName,
                        item.ItemType,
                        item.RemovedIngredientNames,
                        item.AddedIngredientNames,
                        item.UnitPrice,
                        item.Quantity,
                        item.LineTotal
                    })
                    .ToList()
            })
            .ToListAsync();

        var orderViewModels = orders
            .Select(order => new MemberOrderListItemViewModel
            {
                OrderNumber = order.OrderNumber,
                Type = order.Type.ToString(),
                Status = order.Status.ToString(),
                PaymentStatus = order.PaymentStatus.ToString(),
                PaymentMethod = order.PaymentMethod.ToString(),
                IsManualPayment = order.IsManualPayment,
                PaymentInstallments = order.PaymentInstallments,
                CreatedAtUtc = order.CreatedAtUtc,
                CreatedAtLocal = order.CreatedAtUtc.ToClubTime(),
                DeliveryDate = order.DeliveryDate,
                DeliveryTimeSlot = order.DeliveryTimeSlot,
                DeliveryMethod = order.DeliveryMethod.ToString(),
                Total = order.Total,
                DiscountCode = order.DiscountCode,
                CampaignDiscountPercent = order.CampaignDiscountPercent,
                DiscountAmount = order.DiscountAmount,
                ItemCount = order.Items.Sum(item => item.Quantity),
                Items = order.Items
                    .Select(item => new MemberOrderItemViewModel
                    {
                        ProductName = item.ProductName,
                        ItemType = item.ItemType.ToString(),
                        RemovedIngredientNames = item.RemovedIngredientNames,
                        AddedIngredientNames = item.AddedIngredientNames,
                        UnitPrice = item.UnitPrice,
                        Quantity = item.Quantity,
                        LineTotal = item.LineTotal
                    })
                    .ToList()
            })
            .ToList();

        return View(new MemberOrdersIndexViewModel
        {
            Orders = orderViewModels
        });
    }
}
