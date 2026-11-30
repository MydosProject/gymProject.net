using System.ComponentModel.DataAnnotations;

namespace NO23.Web.Domain.Enums;

public enum ExpenseCategory
{
    [Display(Name = "Kira")]
    Rent = 1,

    [Display(Name = "Personel maaşları")]
    Salaries = 2,

    [Display(Name = "Antrenör ödemeleri")]
    TrainerPayments = 3,

    [Display(Name = "Kitchen malzemeleri")]
    KitchenSupplies = 4,

    [Display(Name = "Faturalar (elektrik, su, internet)")]
    Utilities = 5,

    [Display(Name = "Ekipman ve bakım")]
    Equipment = 6,

    [Display(Name = "Reklam ve pazarlama")]
    Marketing = 7,

    [Display(Name = "Vergi ve muhasebe")]
    Taxes = 8,

    [Display(Name = "Diğer")]
    Other = 99
}
