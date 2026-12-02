using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.ViewModels.Plans;

namespace NO23.Web.Services;

public class ServicePackageCatalogService(ApplicationDbContext dbContext)
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    public async Task<IReadOnlyList<ServicePackageCardViewModel>> LoadAsync(ServicePackageCategory category)
    {
        var packages = await dbContext.ServicePackages.AsNoTracking()
            .Include(x => x.Features).Include(x => x.Variants).Include(x => x.MembershipPackage)
            .Where(x => x.Category == category && x.IsActive)
            .OrderBy(x => x.DisplayOrder).ThenBy(x => x.Name)
            .ToListAsync();
        var regularPtReference = packages.Where(x => x.Slug == "pt-flex")
            .SelectMany(x => x.Variants).Where(IsPricedPt)
            .OrderBy(x => x.PersonalTrainingSessionCount).FirstOrDefault();

        return packages.Select(package =>
        {
            var featureTexts = package.Features.OrderBy(x => x.DisplayOrder).Select(x => x.Text).ToList();
            var activeVariants = package.Variants.Where(x => x.IsActive &&
                (category != ServicePackageCategory.KidsClub || x.KidsClassCreditCount == 8)).OrderBy(x => x.DisplayOrder).ToList();
            var ptReference = PtReference(package, regularPtReference);
            // DÜET compares with its own smallest option; the other PT packages with FLEX.
            var ptReferenceLabel = package.Slug == DuetLessons.PackageSlug && ptReference is not null
                ? $"{ptReference.Name} birim fiyatına göre" : null;
            var variants = activeVariants.Select(x => Present(x, package.Variants, ptReference, ptReferenceLabel)).ToList();
            // Ambiguous options for the same rights and term remain individually
            // selectable instead of silently choosing one price or entitlement.
            var standardVariants = activeVariants.Where(IsStandardGroupOption)
                .GroupBy(x => (x.ReformerClassCreditCount, x.PerformanceClassCreditCount, x.GroupClassCreditCount, x.DurationMonths))
                .Where(group => group.Count() == 1).Select(group => group.Single()).OrderBy(x => x.DisplayOrder).ToList();
            var lessonOptions = category == ServicePackageCategory.GroupClasses
                ? standardVariants
                    .GroupBy(x => (x.ReformerClassCreditCount, x.PerformanceClassCreditCount, x.GroupClassCreditCount))
                    .Select(group => new GroupPackageLessonOptionViewModel
                    {
                        Key = $"r{group.Key.ReformerClassCreditCount}-p{group.Key.PerformanceClassCreditCount}-g{group.Key.GroupClassCreditCount}",
                        Label = $"{group.Key.ReformerClassCreditCount + group.Key.PerformanceClassCreditCount + group.Key.GroupClassCreditCount} ders",
                        IsRecommended = group.Any(x => x.IsRecommended),
                        Variants = group.OrderBy(x => x.DurationMonths).ThenBy(x => x.DisplayOrder)
                            .Select(x => variants.Single(item => item.Id == x.Id)).ToList()
                    }).ToList()
                : [];
            var groupedIds = lessonOptions.SelectMany(x => x.Variants).Select(x => x.Id).ToHashSet();
            return new ServicePackageCardViewModel
            {
                CategoryTitle = CategoryTitle(category), Slug = package.Slug,
                Name = package.Name, Subtitle = package.Subtitle, Description = package.Description,
                IsFeatured = package.IsFeatured,
                MembershipCode = package.MembershipPackage?.Code.ToString().ToUpperInvariant(),
                Features = featureTexts.Where(x => !IsCommercialHighlight(x)).ToList(),
                Highlights = featureTexts.Where(IsCommercialHighlight).Concat(BenefitLabels(package)).ToList(),
                Variants = variants,
                GroupLessonOptions = lessonOptions,
                OtherGroupVariants = lessonOptions.Count > 0 ? variants.Where(x => !groupedIds.Contains(x.Id)).ToList() : []
            };
        }).ToList();
    }

    public static ServicePackageVariantCardViewModel Present(ServicePackageVariant variant,
        IEnumerable<ServicePackageVariant>? siblings = null, ServicePackageVariant? ptReference = null,
        string? ptReferenceLabel = null)
    {
        var monthly = variant.BillingType == ServicePackageBillingType.MonthlySubscription;
        string? unitPrice = null, savings = null, comparison = null;
        if (!variant.PriceOnRequest)
        {
            decimal? referenceTotal = null;
            if (monthly && variant.DurationMonths is > 0 && variant.MonthlyPrice is > 0)
            {
                var reference = siblings?.Where(x => x.IsActive && !x.PriceOnRequest &&
                    x.BillingType == ServicePackageBillingType.MonthlySubscription &&
                    x.DurationMonths == null && x.MonthlyPrice is > 0 && SameRights(x, variant))
                    .OrderBy(x => x.MonthlyPrice).FirstOrDefault();
                if (reference is not null)
                {
                    referenceTotal = reference.MonthlyPrice * variant.DurationMonths;
                    comparison = $"{reference.Name} seçeneğinin {variant.DurationMonths} aylık bedeline göre";
                }
            }
            else if (!monthly && IsPricedPt(variant))
            {
                unitPrice = $"{Money(variant.TotalPrice / variant.PersonalTrainingSessionCount)} / ders";
                // Compare pure PT lesson bundles whose validity is not shorter than the reference.
                if (ptReference is not null && IsPricedPt(ptReference) &&
                    variant.PersonalTrainingSessionCount > ptReference.PersonalTrainingSessionCount &&
                    IsValidityNotShorter(variant, ptReference))
                {
                    referenceTotal = ptReference.TotalPrice / ptReference.PersonalTrainingSessionCount * variant.PersonalTrainingSessionCount;
                    comparison = ptReferenceLabel ?? $"FLEX {ptReference.PersonalTrainingSessionCount} dersin birim fiyatına göre";
                }
            }
            else if (!monthly && LessonCount(variant) > 0)
            {
                unitPrice = $"{Money(variant.TotalPrice / TotalLessonCount(variant))} / ders";
                var reference = variant.LessonsRenewMonthly && variant.DurationMonths is > 1
                    ? siblings?.Where(x => x.IsActive && !x.PriceOnRequest &&
                        x.BillingType == ServicePackageBillingType.OneTime && x.DurationMonths == 1 &&
                        SameRights(x, variant)).OrderBy(x => x.TotalPrice).FirstOrDefault()
                    : siblings?.Where(x => x.IsActive && !x.PriceOnRequest &&
                        x.BillingType == ServicePackageBillingType.OneTime &&
                        x.DurationMonths == variant.DurationMonths && x.DurationDays == variant.DurationDays &&
                        x.LessonsRenewMonthly == variant.LessonsRenewMonthly &&
                        TotalLessonCount(x) > 0 && TotalLessonCount(x) < TotalLessonCount(variant))
                        .OrderBy(x => TotalLessonCount(x)).FirstOrDefault();
                if (reference is not null)
                {
                    if (variant.LessonsRenewMonthly && variant.DurationMonths is > 1 && SameRights(reference, variant))
                    {
                        referenceTotal = reference.TotalPrice * variant.DurationMonths.Value;
                        comparison = $"{reference.Name} paketinin {variant.DurationMonths} aylık bedeline göre";
                    }
                    else
                    {
                        referenceTotal = reference.TotalPrice / TotalLessonCount(reference) * TotalLessonCount(variant);
                        comparison = $"{reference.Name} birim fiyatına göre";
                    }
                }
            }
            var total = monthly ? (variant.MonthlyPrice ?? 0) * (variant.DurationMonths ?? 1) : variant.TotalPrice;
            if (referenceTotal > total && total > 0)
                savings = $"{Money(referenceTotal.Value - total)} tasarruf (%{((referenceTotal.Value - total) / referenceTotal.Value * 100).ToString("0.#", Turkish)})";
            else
                comparison = null;
        }

        return new ServicePackageVariantCardViewModel
        {
            Id = variant.Id, Name = variant.Name, Rights = Rights(variant), IsRecommended = variant.IsRecommended,
            DurationMonths = variant.DurationMonths, BonusMonths = variant.BonusMonths,
            Price = variant.PriceOnRequest ? "Fiyat için bilgi al" : Money(monthly ? variant.MonthlyPrice ?? 0 : variant.TotalPrice),
            PriceNote = variant.PriceOnRequest ? "Başvuru sonrası teklif" : monthly ? "aylık" : "tek seferlik",
            UnitPrice = unitPrice, Savings = savings, ComparisonNote = comparison,
            BillingNote = monthly
                ? "Aylık fiyat karşılaştırma içindir. Çevrimiçi satın almada seçilen dönemin toplam tutarı tek çekim tahsil edilir; otomatik aylık tahsilat başlatılmaz. Başvuru tek başına ödeme oluşturmaz."
                : null,
            CommitmentNote = variant.BonusMonths > 0 && variant.DurationMonths is > 0
                ? $"{variant.DurationMonths} aylık paketin {variant.BonusMonths} ayı hediye. Hediye ay dahil toplam kullanım süresi {variant.DurationMonths} ay."
                : monthly && variant.DurationMonths is > 0 && !variant.PriceOnRequest
                ? $"{variant.DurationMonths} ay boyunca toplam {Money((variant.MonthlyPrice ?? 0) * variant.DurationMonths.Value)}"
                : variant.DurationDays is > 0 ? $"Kullanım süresi: {variant.DurationDays} gün"
                : variant.DurationMonths is > 0 ? $"Kullanım süresi: {variant.DurationMonths} ay" : null
        };
    }

    public static string Rights(ServicePackageVariant x) => (x.LessonsRenewMonthly || x.BillingType == ServicePackageBillingType.MonthlySubscription ? "Her ay: " : "") + string.Join(" · ", new[]
    {
        x.PersonalTrainingSessionCount > 0 ? $"{x.PersonalTrainingSessionCount} PT dersi" : null,
        x.ReformerClassCreditCount > 0 ? $"{x.ReformerClassCreditCount} Reformer dersi" : null,
        x.PerformanceClassCreditCount > 0 ? $"{x.PerformanceClassCreditCount} Performance dersi" : null,
        x.GroupClassCreditCount > 0 ? $"{x.GroupClassCreditCount} grup dersi" : null,
        x.KidsClassCreditCount > 0 ? $"{x.KidsClassCreditCount} ders" : null
    }.Where(x => x is not null));

    public static string CategoryTitle(ServicePackageCategory category) => category switch
    {
        ServicePackageCategory.Membership => "Üyelik", ServicePackageCategory.PersonalTraining => "Personal Training",
        ServicePackageCategory.GroupClasses => "Grup Dersleri", ServicePackageCategory.KidsClub => "Kids Club", _ => "Paketler"
    };

    private static string Money(decimal amount) => $"{amount.ToString("N2", Turkish)} ₺";
    private static bool IsStandardGroupOption(ServicePackageVariant variant) =>
        variant.BillingType == ServicePackageBillingType.OneTime && variant.DurationDays is null &&
        variant.DurationMonths is 1 or 6 or 12 && (variant.DurationMonths == 1 || variant.LessonsRenewMonthly) &&
        variant.PersonalTrainingSessionCount == 0 && variant.KidsClassCreditCount == 0 &&
        variant.ReformerClassCreditCount + variant.PerformanceClassCreditCount + variant.GroupClassCreditCount > 0;
    private static IEnumerable<string> BenefitLabels(ServicePackage package)
    {
        if (package.KitchenDiscountPercent > 0) yield return $"Kitchen aboneliğinde %{package.KitchenDiscountPercent} indirim";
        if (package.CoffeeDiscountPercent > 0) yield return $"NO:23 Kitchen & Coffee’de %{package.CoffeeDiscountPercent} indirim";
        if (package.ShopDiscountPercent > 0) yield return $"NO:23 Shop ürünlerinde %{package.ShopDiscountPercent} indirim";
        if (package.IncludesRecoveryRoom) yield return "Recovery Room: buz odasını ücretsiz kullanma";
    }
    private static bool IsCommercialHighlight(string text) =>
        text.Contains("indirim", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("hediye", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("ücretsiz", StringComparison.OrdinalIgnoreCase);
    private static int LessonCount(ServicePackageVariant x) => x.PersonalTrainingSessionCount + x.ReformerClassCreditCount +
        x.PerformanceClassCreditCount + x.GroupClassCreditCount + x.KidsClassCreditCount;
    private static int TotalLessonCount(ServicePackageVariant x) => LessonCount(x) *
        (x.LessonsRenewMonthly && x.DurationMonths is > 1 ? x.DurationMonths.Value : 1);
    private static bool IsPricedPt(ServicePackageVariant x) => x.IsActive && !x.PriceOnRequest &&
        x.BillingType == ServicePackageBillingType.OneTime && x.TotalPrice > 0 &&
        x.PersonalTrainingSessionCount > 0 && LessonCount(x) == x.PersonalTrainingSessionCount;
    // A missing period means the bundle does not expire, which is never shorter than a dated one.
    private static bool IsValidityNotShorter(ServicePackageVariant variant, ServicePackageVariant reference)
    {
        var referenceDays = ValidityDays(reference);
        var variantDays = ValidityDays(variant);
        return referenceDays is null ? variantDays is null : variantDays is null || variantDays >= referenceDays;
    }
    private static int? ValidityDays(ServicePackageVariant x) =>
        x.DurationDays is > 0 ? x.DurationDays : x.DurationMonths is > 0 ? x.DurationMonths * 30 : null;
    private static ServicePackageVariant? PtReference(ServicePackage package, ServicePackageVariant? regularReference) =>
        package.Slug == "duet-pt"
            ? package.Variants.Where(IsPricedPt).OrderBy(x => x.PersonalTrainingSessionCount).FirstOrDefault()
            : regularReference;
    private static bool SameRights(ServicePackageVariant a, ServicePackageVariant b) =>
        a.PersonalTrainingSessionCount == b.PersonalTrainingSessionCount && a.ReformerClassCreditCount == b.ReformerClassCreditCount &&
        a.PerformanceClassCreditCount == b.PerformanceClassCreditCount && a.GroupClassCreditCount == b.GroupClassCreditCount &&
        a.KidsClassCreditCount == b.KidsClassCreditCount;
}
