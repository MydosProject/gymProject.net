using System.Globalization;
using NO23.Web.Domain.Enums;

namespace NO23.Web.Services;

// Where orders can go. Kitchen meals are prepared fresh at the club, so they are delivered only
// within Bandırma (Balıkesir) or picked up at the club. Other products (NO23 Shop) are shipped to
// any address in Turkey and are not picked up at the club.
public static class DeliveryArea
{
    public const string KitchenCity = "Balıkesir";
    public static readonly IReadOnlyList<string> KitchenDistricts = ["Bandırma"];
    public static string KitchenAreaName => $"{string.Join(", ", KitchenDistricts)} ({KitchenCity})";

    private static readonly StringComparer Turkish = StringComparer.Create(CultureInfo.GetCultureInfo("tr-TR"), ignoreCase: true);

    public static bool IsInKitchenArea(string? city, string? district) =>
        Turkish.Equals(city?.Trim() ?? string.Empty, KitchenCity) &&
        KitchenDistricts.Contains(district?.Trim() ?? string.Empty, Turkish);

    // Cash is paid at the club before a one-time order is prepared, so it only goes with club pickup.
    // (Kitchen packages are paid once at the club before the plan starts, so they may still use cash.)
    public static string? CheckPayment(PaymentMethod payment, OrderDeliveryMethod method) =>
        payment == PaymentMethod.Cash && method != OrderDeliveryMethod.ClubPickup
            ? "Nakit ödeme yalnızca salondan teslim alınan siparişlerde geçerli. Adrese teslim için kredi kartı veya havale / EFT seç."
            : null;

    // Null when the delivery is allowed for an order containing these kinds of items.
    public static string? Check(OrderDeliveryMethod method, string? city, string? district, bool hasKitchen, bool hasOtherProducts)
    {
        if (method == OrderDeliveryMethod.ClubPickup)
        {
            if (!hasOtherProducts) return null;
            return hasKitchen
                ? "Sepetinde NO23 Shop ürünü olduğu için salondan teslim seçilemez; siparişin adrese gönderilir."
                : "Salondan teslim yalnızca Kitchen siparişlerinde var. NO23 Shop ürünleri adrese gönderilir.";
        }

        if (!hasKitchen || IsInKitchenArea(city, district)) return null;
        return hasOtherProducts
            ? $"Sepetinde Kitchen ürünü olduğu için teslimat adresi {KitchenAreaName} içinde olmalı."
            : $"Kitchen siparişleri yalnızca {KitchenAreaName} içine teslim edilir. Bu bölge dışındaysan salondan teslimi seçebilirsin.";
    }
}
