using LumaBeauty.Api.Areas.Admin.Controllers;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace LumaBeauty.Api.Areas.Admin.Infrastructure;

/// <summary>
/// An action parameter called <c>id</c> is the record the address names (<c>/admin/orders/details/ord-1</c>), and
/// nothing else may supply it. MVC's default looks at the posted form first, then the route, then the query string, so
/// a form with a field called <c>Id</c> would quietly replace the record in the address: the status page would show
/// another record's error, a save would land on another record. This binds such parameters to the route only, for
/// every administration controller, instead of asking each action to remember <c>[FromRoute]</c>.
/// </summary>
public sealed class RouteIdParameterConvention : IParameterModelConvention
{
    public void Apply(ParameterModel parameter)
    {
        if (parameter.ParameterName != "id"
            || parameter.BindingInfo?.BindingSource is not null
            || !parameter.Action.Controller.ControllerType.IsSubclassOf(typeof(AdminControllerBase)))
        {
            return;
        }

        parameter.BindingInfo ??= new BindingInfo();
        parameter.BindingInfo.BindingSource = BindingSource.Path;
    }
}
