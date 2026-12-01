using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using NO23.Web.Infrastructure.Validation;

namespace NO23.Web.ViewModels.Admin;

public class MemberEditViewModel
{
    public int Id { get; set; }

    [Required, StringLength(80), Display(Name = "Ad")]
    public string FirstName { get; set; } = string.Empty;

    [Required, StringLength(80), Display(Name = "Soyad")]
    public string LastName { get; set; } = string.Empty;

    [Required(ErrorMessage = "TC Kimlik No alanı zorunludur.")]
    [RegularExpression(@"^[1-9][0-9]{10}$", ErrorMessage = "TC Kimlik No 11 rakamdan oluşmalıdır.")]
    [TurkishNationalIdentityNumber]
    [Display(Name = "TC Kimlik No")]
    public string NationalIdentityNumber { get; set; } = string.Empty;

    [MemberBirthDate, DataType(DataType.Date), Display(Name = "Doğum tarihi")]
    public DateOnly? BirthDate { get; set; }

    [EmailAddress, StringLength(256), Display(Name = "E-posta (opsiyonel)")]
    public string? Email { get; set; }

    [NO23.Web.Infrastructure.Validation.TurkishPhone, StringLength(40), Display(Name = "Telefon")]
    public string? PhoneNumber { get; set; }

    [StringLength(120), Display(Name = "Veli adı soyadı")]
    public string? GuardianName { get; set; }

    [NO23.Web.Infrastructure.Validation.TurkishPhone, StringLength(40), Display(Name = "Veli telefonu")]
    public string? GuardianPhone { get; set; }

    [Display(Name = "Paket ve süre")]
    public int? ServicePackageVariantId { get; set; }

    [DataType(DataType.Date), Display(Name = "Üyelik bitiş tarihi")]
    public DateOnly? MembershipEndsOn { get; set; }

    // Confirms cancelling (and refunding) lessons and group bookings after an earlier new end date.
    [Display(Name = "Yeni bitişten sonraki dersleri iptal et ve hakları iade et")]
    public bool CancelBookingsAfterEnd { get; set; }

    // The member's stored package, so the page can tell a change (display only; the server re-reads it).
    public int? OriginalServicePackageVariantId { get; set; }

    // Required when the package changes: a free correction, or a sale that creates a payment record.
    [Display(Name = "Paket değişikliği türü")]
    public PackageChangeKind? PackageChange { get; set; }

    [ModelBinder(BinderType = typeof(MoneyAmountModelBinder))]
    [Display(Name = "Satış tutarı (₺)")]
    public decimal? PackageChangeAmount { get; set; }

    [Display(Name = "Ödeme yöntemi")]
    public NO23.Web.Domain.Enums.PaymentMethod PackageChangeMethod { get; set; } = NO23.Web.Domain.Enums.PaymentMethod.Cash;

    [StringLength(32), Display(Name = "Kids aile kodu")]
    public string? FamilyCode { get; set; }

    [StringLength(160), Display(Name = "Fitness hedefi")]
    public string? FitnessGoal { get; set; }

    [Range(0, int.MaxValue), Display(Name = "Kalan ders hakkı")]
    public int RemainingClassCredits { get; set; }

    [Display(Name = "Personel trainer")]
    public int? AssignedTrainerId { get; set; }
}

public enum PackageChangeKind
{
    [Display(Name = "Düzeltme — yanlış girilen paketi düzelt (ödeme kaydı oluşmaz)")]
    Correction = 1,

    [Display(Name = "Yeni satış — üye yeni paketi satın aldı (ödeme kaydı oluşur)")]
    Sale = 2
}

public class MemberCreateViewModel
{
    public ManualPaymentInputViewModel Payment { get; set; } = new();
    [Required, StringLength(80), Display(Name = "Ad")]
    public string FirstName { get; set; } = string.Empty;
    [Required, StringLength(80), Display(Name = "Soyad")]
    public string LastName { get; set; } = string.Empty;
    [Required(ErrorMessage = "TC Kimlik No alanı zorunludur.")]
    [RegularExpression(@"^[1-9][0-9]{10}$", ErrorMessage = "TC Kimlik No 11 rakamdan oluşmalıdır.")]
    [TurkishNationalIdentityNumber]
    [Display(Name = "TC Kimlik No")]
    public string NationalIdentityNumber { get; set; } = string.Empty;
    [Required(ErrorMessage = BirthDateValidation.RequiredMessage)]
    [MemberBirthDate, DataType(DataType.Date), Display(Name = "Doğum tarihi")]
    public DateOnly? BirthDate { get; set; }
    [EmailAddress, StringLength(256), Display(Name = "E-posta (opsiyonel)")]
    public string? Email { get; set; }
    [NO23.Web.Infrastructure.Validation.TurkishPhone, StringLength(40), Display(Name = "Telefon")]
    public string? PhoneNumber { get; set; }
    [StringLength(120), Display(Name = "Veli adı soyadı")]
    public string? GuardianName { get; set; }
    [NO23.Web.Infrastructure.Validation.TurkishPhone, StringLength(40), Display(Name = "Veli telefonu")]
    public string? GuardianPhone { get; set; }
    [Required, StringLength(100, MinimumLength = 8), DataType(DataType.Password), Display(Name = "Geçici parola")]
    public string Password { get; set; } = string.Empty;
    [Required, Range(1, int.MaxValue), Display(Name = "Paket ve süre")]
    public int? ServicePackageVariantId { get; set; }
    [StringLength(32), Display(Name = "Kids aile kodu")]
    public string? FamilyCode { get; set; }
    [StringLength(160), Display(Name = "Fitness hedefi")]
    public string? FitnessGoal { get; set; }
    [Display(Name = "Personel trainer")]
    public int? AssignedTrainerId { get; set; }
}

public class ManualMemberPackageOptionViewModel
{
    public int Id { get; init; }
    public int PackageId { get; init; }
    public string PackageName { get; init; } = string.Empty;
    public string VariantName { get; init; } = string.Empty;
    public string GroupName { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string Price { get; init; } = string.Empty;
    public string PriceNote { get; init; } = string.Empty;
    public string? TotalPrice { get; init; }
    public string? Duration { get; init; }
    public string Rights { get; init; } = string.Empty;
    public decimal? PaymentAmount { get; init; }
    public bool PriceOnRequest { get; init; }
}

public class MemberDeleteViewModel
{
    public int Id { get; init; }
    public string FullName { get; init; } = string.Empty;
    public string Email { get; init; } = string.Empty;
    public string PackageName { get; init; } = string.Empty;
    public bool HasRelatedHistory { get; init; }
    public int OrderCount { get; init; }
    public int PersonalTrainingSessionCount { get; init; }
    public int KitchenSubscriptionCount { get; init; }

    // Unpaid installments on valid plans; a member who still owes money cannot be deleted.
    public decimal OpenDebt { get; init; }
}
