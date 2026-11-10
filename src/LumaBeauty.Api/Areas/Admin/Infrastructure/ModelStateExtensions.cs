using LumaBeauty.Application.Common;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace LumaBeauty.Api.Areas.Admin.Infrastructure;

public static class ModelStateExtensions
{
    /// <summary>
    /// Shows a handler's failure on the form it came from. Each field message is attached to the field it names (the
    /// match with the form's property paths ignores case, so <c>name.en</c> reaches <c>Name.En</c> and
    /// <c>variants[0].price</c> reaches <c>Variants[0].Price</c>); a failure with no fields becomes a message for the
    /// whole form.
    /// </summary>
    public static void AddAppError(this ModelStateDictionary modelState, AppError error)
    {
        if (error.Fields is not { Count: > 0 })
        {
            modelState.AddModelError(string.Empty, error.Message);
            return;
        }

        foreach (var (field, messages) in error.Fields)
        {
            foreach (var message in messages)
            {
                modelState.AddModelError(field, message);
            }
        }
    }
}
