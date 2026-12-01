using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Primitives;
using NO23.Web.Infrastructure.Validation;
using NO23.Web.ViewModels.Admin;

namespace NO23.Tests;

// On a Turkish server the default binder read "14000.0" as 140000: a FLEX package was saved at ten times its price.
public class DecimalInputBindingTests
{
    [Theory]
    [InlineData("14000.0", "14000")]
    [InlineData("14000.00", "14000")]
    [InlineData("14000,00", "14000")]
    [InlineData("82,5", "82.5")]
    [InlineData("82.5", "82.5")]
    [InlineData("-3", "-3")]
    public void AnyDecimalField_ReadsEitherSeparatorAsTheDecimalPoint(string input, string expected)
    {
        var context = Context(new DecimalInputModelBinder(), input);

        Assert.Equal(0, context.ModelState.ErrorCount);
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), context.Result.Model);
    }

    [Theory]
    [InlineData("1.400.000")]
    [InlineData("14.000,00")]
    [InlineData("on dört")]
    public void AnyDecimalField_RefusesThousandsSeparatorsInsteadOfGuessing(string input)
    {
        var context = Context(new DecimalInputModelBinder(), input);

        Assert.Equal(1, context.ModelState.ErrorCount);
        Assert.Contains("geçerli bir sayı", context.ModelState["Value"]!.Errors.Single().ErrorMessage);
    }

    [Fact]
    public void EveryDecimalWithoutItsOwnBinder_UsesTheCultureSafeOne()
    {
        var provider = new DecimalInputModelBinderProvider();
        var metadata = new EmptyModelMetadataProvider();

        Assert.IsType<DecimalInputModelBinder>(provider.GetBinder(new ProviderContext(metadata.GetMetadataForType(typeof(decimal)))));
        Assert.IsType<DecimalInputModelBinder>(provider.GetBinder(new ProviderContext(metadata.GetMetadataForType(typeof(decimal?)))));
        Assert.Null(provider.GetBinder(new ProviderContext(metadata.GetMetadataForType(typeof(int)))));
    }

    [Theory]
    [InlineData(typeof(ServicePackageVariantFormViewModel), nameof(ServicePackageVariantFormViewModel.TotalPrice))]
    [InlineData(typeof(ServicePackageVariantFormViewModel), nameof(ServicePackageVariantFormViewModel.MonthlyPrice))]
    [InlineData(typeof(ShopProductFormViewModel), nameof(ShopProductFormViewModel.UnitPrice))]
    [InlineData(typeof(KitchenMenuItemFormViewModel), nameof(KitchenMenuItemFormViewModel.UnitPrice))]
    [InlineData(typeof(DiscountCampaignFormViewModel), nameof(DiscountCampaignFormViewModel.MinimumSubtotal))]
    [InlineData(typeof(MemberEditViewModel), nameof(MemberEditViewModel.PackageChangeAmount))]
    [InlineData(typeof(ExpenseInputViewModel), nameof(ExpenseInputViewModel.Amount))]
    public void PriceFields_UseTheMoneyBinder(Type model, string property) =>
        Assert.Equal(typeof(MoneyAmountModelBinder), model.GetProperty(property)!.GetCustomAttribute<ModelBinderAttribute>()!.BinderType);

    [Theory]
    [InlineData("14000.0", true)]
    [InlineData("14000,00", true)]
    [InlineData("14.000,00", true)]
    [InlineData("14.000", false)]
    [InlineData("14000.000", false)]
    public void Prices_AreReadTheSameWay_AndAmbiguousOnesAreRefused(string input, bool accepted)
    {
        var context = Context(new MoneyAmountModelBinder(), input);

        Assert.Equal(accepted, context.ModelState.ErrorCount == 0);
        if (accepted) Assert.Equal(14000m, context.Result.Model);
    }

    private static ModelBindingContext Context(IModelBinder binder, string input)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
        try
        {
            var context = DefaultModelBindingContext.CreateBindingContext(
                new ActionContext { HttpContext = new DefaultHttpContext(), RouteData = new(), ActionDescriptor = new() },
                new FormValueProvider(BindingSource.Form,
                    new FormCollection(new Dictionary<string, StringValues> { ["Value"] = input }), CultureInfo.CurrentCulture),
                new EmptyModelMetadataProvider().GetMetadataForType(typeof(decimal?)), null, "Value");
            binder.BindModelAsync(context).GetAwaiter().GetResult();
            return context;
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    private sealed class ProviderContext(ModelMetadata metadata) : ModelBinderProviderContext
    {
        public override BindingInfo BindingInfo => new();
        public override ModelMetadata Metadata => metadata;
        public override IModelMetadataProvider MetadataProvider => new EmptyModelMetadataProvider();
        public override IModelBinder CreateBinder(ModelMetadata metadata) => throw new NotSupportedException();
    }
}
