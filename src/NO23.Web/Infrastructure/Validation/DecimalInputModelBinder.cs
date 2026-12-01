using System.Globalization;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace NO23.Web.Infrastructure.Validation;

// Reads decimals the same way whatever the server culture is: either "." or "," is the decimal point and
// thousands separators are refused. The default binder follows the server culture, so on a Turkish server
// "14000.0" silently became 140000.
public sealed class DecimalInputModelBinder : IModelBinder
{
    public Task BindModelAsync(ModelBindingContext context)
    {
        var value = context.ValueProvider.GetValue(context.ModelName);
        if (value == ValueProviderResult.None) return Task.CompletedTask;
        context.ModelState.SetModelValue(context.ModelName, value);
        var text = value.FirstValue?.Trim();
        if (string.IsNullOrEmpty(text))
            context.Result = ModelBindingResult.Success(null);
        else if (TryParse(text, out var number))
            context.Result = ModelBindingResult.Success(number);
        else
            context.ModelState.TryAddModelError(context.ModelName,
                $"{context.ModelMetadata.GetDisplayName()} için geçerli bir sayı girin (örnek: 12,5).");
        return Task.CompletedTask;
    }

    public static bool TryParse(string text, out decimal number) =>
        decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out number);
}

// Used for every decimal field that does not name its own binder (money fields use MoneyAmountModelBinder).
public sealed class DecimalInputModelBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context) =>
        context.Metadata.BinderType is null && context.Metadata.UnderlyingOrModelType == typeof(decimal)
            ? new DecimalInputModelBinder()
            : null;
}
