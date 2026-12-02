using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Data.Seed;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.ViewModels.Admin;
using NO23.Web.Services;

namespace NO23.Web.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = ApplicationRoles.Admin)]
public class ServicePackagesController(ApplicationDbContext dbContext) : Controller
{
    public async Task<IActionResult> Index(ServicePackageCategory? category = null)
    {
        var query = dbContext.ServicePackages.AsNoTracking();
        if (category.HasValue)
        {
            query = query.Where(x => x.Category == category.Value);
        }

        var items = await query
            .OrderBy(x => x.Category).ThenBy(x => x.DisplayOrder)
            .Select(x => new { x.Id, x.Category, x.Name, x.Subtitle, x.IsFeatured,
                x.IsActive, x.DisplayOrder, VariantCount = x.Variants.Count }).ToListAsync();
        ViewData["PackageCategory"] = category;
        return View(items.Select(x => new ServicePackageListItemViewModel
        { Id=x.Id,Category=CategoryName(x.Category),Name=x.Name,Subtitle=x.Subtitle,
          IsFeatured=x.IsFeatured,IsActive=x.IsActive,DisplayOrder=x.DisplayOrder,VariantCount=x.VariantCount }).ToList());
    }

    [HttpGet]
    public async Task<IActionResult> Create(ServicePackageCategory? category = null)
    { var model = new ServicePackageFormViewModel { Category = category ?? ServicePackageCategory.Membership, IsActive = true, DisplayOrder = 10 }; await PopulateAsync(model); return View(model); }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(ServicePackageFormViewModel model)
    {
        await ValidatePackageAsync(model, null);
        if (!ModelState.IsValid) { await PopulateAsync(model); return View(model); }
        var item = new ServicePackage(); Apply(item, model); ApplyFeatures(item, model.FeaturesText);
        dbContext.ServicePackages.Add(item); await dbContext.SaveChangesAsync();
        return RedirectToAction(nameof(Edit), new { id = item.Id });
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id)
    {
        var item = await dbContext.ServicePackages.AsNoTracking().Include(x => x.Features)
            .FirstOrDefaultAsync(x => x.Id == id); if (item is null) return NotFound();
        var model = new ServicePackageFormViewModel
        { Id = item.Id, Category = item.Category, Slug = item.Slug, Name = item.Name,
          Subtitle = item.Subtitle, Description = item.Description, MembershipPackageId = item.MembershipPackageId,
          IsFeatured = item.IsFeatured, IsActive = item.IsActive, DisplayOrder = item.DisplayOrder,
          KitchenDiscountPercent = item.KitchenDiscountPercent, CoffeeDiscountPercent = item.CoffeeDiscountPercent, ShopDiscountPercent = item.ShopDiscountPercent, IncludesRecoveryRoom = item.IncludesRecoveryRoom,
          FeaturesText = string.Join(Environment.NewLine, item.Features.OrderBy(x => x.DisplayOrder).Select(x => x.Text)) };
        await PopulateAsync(model); return View(model);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, ServicePackageFormViewModel model)
    {
        if (id != model.Id) return BadRequest(); await ValidatePackageAsync(model, id);
        if (!ModelState.IsValid) { await PopulateAsync(model); return View(model); }
        var item = await dbContext.ServicePackages.Include(x => x.Features).FirstOrDefaultAsync(x => x.Id == id);
        if (item is null) return NotFound(); Apply(item, model);
        dbContext.ServicePackageFeatures.RemoveRange(item.Features); item.Features.Clear(); ApplyFeatures(item, model.FeaturesText);
        await dbContext.SaveChangesAsync(); return RedirectToAction(nameof(Edit), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id)
    {
        var item = await dbContext.ServicePackages.FindAsync(id); if (item is null) return NotFound();
        dbContext.ServicePackages.Remove(item); await dbContext.SaveChangesAsync(); return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> CreateVariant(int packageId)
    {
        var name = await dbContext.ServicePackages.Where(x => x.Id == packageId).Select(x => x.Name).FirstOrDefaultAsync();
        if (name is null) return NotFound(); return View("Variant", new ServicePackageVariantFormViewModel
        { ServicePackageId = packageId, PackageName = name, BillingType = ServicePackageBillingType.OneTime, IsActive = true, DisplayOrder = 10 });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateVariant(ServicePackageVariantFormViewModel model)
    {
        await ValidateVariantAsync(model, null); if (!ModelState.IsValid) { await SetPackageNameAsync(model); return View("Variant", model); }
        var item = new ServicePackageVariant(); Apply(item, model); dbContext.ServicePackageVariants.Add(item);
        await dbContext.SaveChangesAsync(); return RedirectToAction(nameof(Edit), new { id = model.ServicePackageId });
    }

    [HttpGet]
    public async Task<IActionResult> EditVariant(int id)
    {
        var item = await dbContext.ServicePackageVariants.AsNoTracking().Include(x => x.ServicePackage).FirstOrDefaultAsync(x => x.Id == id);
        if (item is null) return NotFound(); return View("Variant", Map(item));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> EditVariant(int id, ServicePackageVariantFormViewModel model)
    {
        if (id != model.Id) return BadRequest(); await ValidateVariantAsync(model, id);
        if (!ModelState.IsValid) { await SetPackageNameAsync(model); return View("Variant", model); }
        var item = await dbContext.ServicePackageVariants.FirstOrDefaultAsync(x => x.Id == id); if (item is null) return NotFound();
        Apply(item, model); await dbContext.SaveChangesAsync(); return RedirectToAction(nameof(Edit), new { id = model.ServicePackageId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteVariant(int id)
    {
        var item = await dbContext.ServicePackageVariants.FindAsync(id); if (item is null) return NotFound();
        var packageId = item.ServicePackageId; dbContext.ServicePackageVariants.Remove(item); await dbContext.SaveChangesAsync();
        return RedirectToAction(nameof(Edit), new { id = packageId });
    }

    private async Task PopulateAsync(ServicePackageFormViewModel model)
    {
        model.MembershipPackages = await dbContext.MembershipPackages.AsNoTracking()
            .Where(x => x.Code != MembershipPackageCode.KitchenOnly).OrderBy(x => x.DisplayOrder)
            .Select(x => new MembershipPackageSelectOptionViewModel { Id = x.Id, Name = x.Name }).ToListAsync();
        if (model.Id > 0)
        {
            var variants = await dbContext.ServicePackageVariants.AsNoTracking().Where(x => x.ServicePackageId == model.Id)
                .OrderBy(x => x.DisplayOrder).ToListAsync();
            model.Variants = variants.Select(x => new ServicePackageVariantListItemViewModel
            { Id = x.Id, Name = x.Name, Price = ServicePackageCatalogService.Present(x).Price,
              Rights = Rights(x), IsRecommended = x.IsRecommended, IsActive = x.IsActive }).ToList();
        }
    }

    private async Task ValidatePackageAsync(ServicePackageFormViewModel model, int? id)
    {
        if (model.MembershipPackageId.HasValue && await dbContext.MembershipPackages.AnyAsync(x =>
                x.Id == model.MembershipPackageId && x.Code == MembershipPackageCode.KitchenOnly))
            ModelState.AddModelError(nameof(model.MembershipPackageId), "Kitchen hesabı spor üyeliği seviyesi olarak kullanılamaz.");
        if (!string.IsNullOrWhiteSpace(model.Slug) && await dbContext.ServicePackages.AnyAsync(x => x.Slug == model.Slug.Trim().ToLower() && (!id.HasValue || x.Id != id)))
            ModelState.AddModelError(nameof(model.Slug), "Bu URL kodu kullanılıyor.");
        if (model.Category == ServicePackageCategory.Membership && !model.MembershipPackageId.HasValue)
            ModelState.AddModelError(nameof(model.MembershipPackageId), "Membership paketleri bir üyelik seviyesine bağlanmalıdır.");
    }

    private async Task ValidateVariantAsync(ServicePackageVariantFormViewModel model, int? id)
    {
        if (!await dbContext.ServicePackages.AnyAsync(x => x.Id == model.ServicePackageId)) ModelState.AddModelError(string.Empty, "Paket bulunamadı.");
        if (await dbContext.ServicePackageVariants.AnyAsync(x => x.ServicePackageId == model.ServicePackageId && x.Name == model.Name && (!id.HasValue || x.Id != id)))
            ModelState.AddModelError(nameof(model.Name), "Aynı adlı varyant zaten var.");
        if (!model.PriceOnRequest && model.BillingType == ServicePackageBillingType.MonthlySubscription && model.MonthlyPrice is not > 0 && PriceWasRead(nameof(model.MonthlyPrice)))
            ModelState.AddModelError(nameof(model.MonthlyPrice), "Aylık abonelikte sıfırdan büyük aylık fiyat zorunludur.");
        if (!model.PriceOnRequest && model.BillingType == ServicePackageBillingType.OneTime && model.TotalPrice <= 0 && PriceWasRead(nameof(model.TotalPrice)))
            ModelState.AddModelError(nameof(model.TotalPrice), "Toplam fiyat sıfırdan büyük olmalıdır veya teklif seçeneğini işaretlemelisin.");
        // Left empty, a one-time package would silently run for one month: too short for most lesson packs.
        if (model.BillingType == ServicePackageBillingType.OneTime && model.DurationMonths is not > 0 && model.DurationDays is not > 0)
            ModelState.AddModelError(nameof(model.DurationDays), "Paketin geçerlilik süresini ay veya gün olarak girin.");
        if (model.BonusMonths > 0 && (model.DurationMonths is not > 0 || !model.LessonsRenewMonthly))
            ModelState.AddModelError(nameof(model.BonusMonths), "Hediye ay için paket süresini ve aylık yenilenen ders haklarını belirtmelisin.");
        if (model.DurationMonths.HasValue && model.BonusMonths > model.DurationMonths.Value)
            ModelState.AddModelError(nameof(model.BonusMonths), "Hediye ay, toplam paket süresinden fazla olamaz.");
    }

    // A monthly subscription's total is its monthly price times its months, as the site shows and the
    // club charges; online renewal reads the stored total, so it is not typed in separately.
    private static decimal SaleTotal(ServicePackageVariantFormViewModel m) =>
        m.BillingType == ServicePackageBillingType.MonthlySubscription && m.MonthlyPrice is > 0
            ? m.MonthlyPrice.Value * (m.DurationMonths ?? 1) : m.TotalPrice;

    // A price that could not be read already has its own message; don't add "must be above zero" to it.
    private bool PriceWasRead(string field) => ModelState[field] is not { Errors.Count: > 0 };

    private async Task SetPackageNameAsync(ServicePackageVariantFormViewModel model) => model.PackageName =
        await dbContext.ServicePackages.Where(x => x.Id == model.ServicePackageId).Select(x => x.Name).FirstOrDefaultAsync() ?? string.Empty;
    private static void Apply(ServicePackage x, ServicePackageFormViewModel m)
    { x.Category=m.Category; x.Slug=m.Slug.Trim().ToLower(); x.Name=m.Name.Trim(); x.Subtitle=m.Subtitle.Trim(); x.Description=m.Description.Trim(); x.MembershipPackageId=m.Category==ServicePackageCategory.Membership?m.MembershipPackageId:null; x.KitchenDiscountPercent=m.KitchenDiscountPercent; x.CoffeeDiscountPercent=m.CoffeeDiscountPercent; x.ShopDiscountPercent=m.ShopDiscountPercent; x.IncludesRecoveryRoom=m.IncludesRecoveryRoom; x.IsFeatured=m.IsFeatured; x.IsActive=m.IsActive; x.DisplayOrder=m.DisplayOrder; x.UpdatedAtUtc=DateTime.UtcNow; }
    private static void ApplyFeatures(ServicePackage x, string text) { var lines=text.Split(['\r','\n'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Distinct(); var i=1; foreach(var line in lines)x.Features.Add(new ServicePackageFeature{Text=line,DisplayOrder=i++}); }
    private static void Apply(ServicePackageVariant x, ServicePackageVariantFormViewModel m)
    { x.ServicePackageId=m.ServicePackageId;x.Name=m.Name.Trim();x.BillingType=m.BillingType;x.DurationMonths=m.DurationMonths;x.DurationDays=m.DurationDays;x.BonusMonths=m.BonusMonths;x.LessonsRenewMonthly=m.LessonsRenewMonthly;x.PriceOnRequest=m.PriceOnRequest;x.MonthlyPrice=m.MonthlyPrice;x.TotalPrice=SaleTotal(m);x.PersonalTrainingSessionCount=m.PersonalTrainingSessionCount;x.ReformerClassCreditCount=m.ReformerClassCreditCount;x.PerformanceClassCreditCount=m.PerformanceClassCreditCount;x.GroupClassCreditCount=m.GroupClassCreditCount;x.KidsClassCreditCount=m.KidsClassCreditCount;x.IncludesGymAccess=false;x.IsRecommended=m.IsRecommended;x.IsActive=m.IsActive;x.DisplayOrder=m.DisplayOrder;x.UpdatedAtUtc=DateTime.UtcNow; }
    private static ServicePackageVariantFormViewModel Map(ServicePackageVariant x)=>new(){Id=x.Id,ServicePackageId=x.ServicePackageId,PackageName=x.ServicePackage.Name,Name=x.Name,BillingType=x.BillingType,DurationMonths=x.DurationMonths,DurationDays=x.DurationDays,BonusMonths=x.BonusMonths,LessonsRenewMonthly=x.LessonsRenewMonthly,PriceOnRequest=x.PriceOnRequest,MonthlyPrice=x.MonthlyPrice,TotalPrice=x.TotalPrice,PersonalTrainingSessionCount=x.PersonalTrainingSessionCount,ReformerClassCreditCount=x.ReformerClassCreditCount,PerformanceClassCreditCount=x.PerformanceClassCreditCount,GroupClassCreditCount=x.GroupClassCreditCount,KidsClassCreditCount=x.KidsClassCreditCount,IncludesGymAccess=x.IncludesGymAccess,IsRecommended=x.IsRecommended,IsActive=x.IsActive,DisplayOrder=x.DisplayOrder};
    private static string Rights(ServicePackageVariant x)=>string.Join(" · ",new[]{x.PersonalTrainingSessionCount>0?$"{x.PersonalTrainingSessionCount} PT":null,x.ReformerClassCreditCount>0?$"{x.ReformerClassCreditCount} Reformer":null,x.PerformanceClassCreditCount>0?$"{x.PerformanceClassCreditCount} Performance":null,x.GroupClassCreditCount>0?$"{x.GroupClassCreditCount} Grup":null,x.KidsClassCreditCount>0?$"{x.KidsClassCreditCount} Kids":null}.Where(x=>x!=null));
    public static string CategoryName(ServicePackageCategory value)=>value switch{ServicePackageCategory.Membership=>"Membership",ServicePackageCategory.PersonalTraining=>"Personal Training",ServicePackageCategory.GroupClasses=>"Grup Dersleri",ServicePackageCategory.KidsClub=>"Kids Club",_=>value.ToString()};
}


