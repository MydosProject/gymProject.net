using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Services;
using NO23.Web.ViewModels.Admin;
using NO23.Web.ViewModels.GuestOrders;
using NO23.Web.ViewModels.Member;
using NO23.Web.ViewModels.Plans;

namespace NO23.Tests;

// Rules found while testing the member panel: delivery dates, phone numbers and monthly package totals.
public class MemberFormRulesTests
{
    private static DateOnly Today => DateOnly.FromDateTime(ClubTime.Today);

    [Fact]
    public void MemberCheckout_RefusesADeliveryDateInThePast_ButAcceptsToday()
    {
        var past = new CheckoutInputViewModel { DeliveryMethod = OrderDeliveryMethod.ClubPickup, FullName = "Selin Kaya", PhoneNumber = "0555 123 45 67", DeliveryDate = Today.AddDays(-1) };
        var today = new CheckoutInputViewModel { DeliveryMethod = OrderDeliveryMethod.ClubPickup, FullName = "Selin Kaya", PhoneNumber = "0555 123 45 67", DeliveryDate = Today };

        Assert.Contains(Errors(past), error => error == "Teslimat tarihi bugünden önce olamaz.");
        Assert.DoesNotContain(Errors(today), error => error.StartsWith("Teslimat tarihi"));
    }

    [Fact]
    public void GuestOrder_RefusesADeliveryDateInThePast()
    {
        var order = new GuestOrderInputViewModel
        {
            DeliveryMethod = OrderDeliveryMethod.ClubPickup, FullName = "Misafir", Email = "misafir@example.com",
            PhoneNumber = "0555 123 45 67", DeliveryDate = Today.AddDays(-2)
        };

        Assert.Contains(Errors(order), error => error == "Teslimat tarihi bugünden önce olamaz.");
    }

    [Theory]
    [InlineData("12", false)]
    [InlineData("abc", false)]
    [InlineData("0555 123 45 67", true)]
    [InlineData("+90 555 123 45 67", true)]
    public void MemberPhoneFields_UseTheTurkishPhoneRule(string phone, bool valid)
    {
        var profile = new MemberProfileIndexViewModel { FirstName = "Selin", LastName = "Kaya", PhoneNumber = phone };
        var renewal = new MembershipRenewalInputViewModel
        {
            VariantId = 1, FullName = "Selin Kaya", Phone = phone, BillingAddress = "Adres", District = "Bandırma", City = "Balıkesir"
        };

        Assert.Equal(valid, !Errors(profile).Any(error => error.Contains("telefon", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(valid, !Errors(renewal).Any(error => error.Contains("telefon", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(valid, !Errors(new PlanApplicationInputViewModel { PhoneNumber = phone })
            .Any(error => error.Contains("telefon numarası", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task MonthlySubscriptionTotal_IsTheMonthlyPriceTimesTheMonths()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var package = new ServicePackage
        {
            Slug = "pro-test", Name = "PRO", Subtitle = "Test", Description = "Test",
            Category = ServicePackageCategory.Membership, IsActive = true
        };
        db.ServicePackages.Add(package);
        await db.SaveChangesAsync();
        var controller = new NO23.Web.Areas.Admin.Controllers.ServicePackagesController(db);

        // The total typed in (1 ₺) is ignored for a monthly subscription.
        var result = await controller.CreateVariant(new ServicePackageVariantFormViewModel
        {
            ServicePackageId = package.Id, Name = "3 Aylık", BillingType = ServicePackageBillingType.MonthlySubscription,
            MonthlyPrice = 19000, DurationMonths = 3, TotalPrice = 1, PersonalTrainingSessionCount = 8, LessonsRenewMonthly = true
        });

        Assert.IsNotType<ViewResult>(result);
        Assert.Equal(57000, (await db.ServicePackageVariants.SingleAsync()).TotalPrice);
    }

    // asp-validation-for renders a message only on <span>; on any other tag the error is never shown.
    [Fact]
    public void ValidationMessages_AreOnSpanTags()
    {
        var web = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(SourceFile())!, "..", "..", "src", "NO23.Web"));
        var wrong = Directory.EnumerateFiles(web, "*.cshtml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .SelectMany(path => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(path), @"<(?!span\b)(\w+)[^>]*\basp-validation-for=")
                .Select(match => $"{Path.GetRelativePath(web, path)}: <{match.Groups[1].Value}>"))
            .ToList();

        Assert.True(Directory.Exists(web), web);
        Assert.Empty(wrong);
    }

    private static string SourceFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static List<string> Errors(object model)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);
        return results.Select(result => result.ErrorMessage ?? "").ToList();
    }
}
