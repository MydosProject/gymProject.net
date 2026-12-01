using NO23.Web.Domain.Enums;

namespace NO23.Web.ViewModels;

public sealed class PaymentMethodSelectorViewModel
{
    public string InputName { get; init; } = "PaymentMethod";
    public PaymentMethod SelectedMethod { get; init; } = PaymentMethod.CreditCard;
    public bool IsCardPaymentAvailable { get; init; }

    // One-time orders: cash is paid at the club, so it only goes with club pickup (see DeliveryArea).
    public bool CashOnlyWithPickup { get; init; }
}
