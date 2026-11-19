using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Brands;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Brands.Commands.CreateBrand;
using LumaBeauty.Application.UseCases.Brands.Commands.DeleteBrand;
using LumaBeauty.Application.UseCases.Brands.Commands.UpdateBrand;
using LumaBeauty.Application.UseCases.Brands.Queries.GetBrandAdmin;
using LumaBeauty.Application.UseCases.Brands.Queries.GetBrandsAdmin;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// Product brands: the list with how many products each carries, the create and edit form (name, origin, logo), and
/// delete, which only works for a brand no product uses. The storefront's brand list reads the same rows, so a change
/// here shows there at once.
/// </summary>
[AdminNav("Brands", "award", 110, Group = "Catalog")]
public sealed class BrandsController : AdminControllerBase
{
    private readonly IMediator _mediator;

    public BrandsController(IMediator mediator) => _mediator = mediator;

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        View(new BrandIndexModel(await _mediator.Send(new GetBrandsAdminQuery(), cancellationToken)));

    [HttpGet]
    public IActionResult Create() => View(new BrandFormModel());

    [HttpPost]
    public async Task<IActionResult> Create(BrandFormModel form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid)
        {
            var result = await _mediator.Send(new CreateBrandCommand(form.ToWriteDto()), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Brand {result.Value!.Name} created.");
                return RedirectToAction(nameof(Index));
            }

            ModelState.AddAppError(result.Error!);
        }

        return View(form);
    }

    [HttpGet]
    public async Task<IActionResult> Edit(string id, CancellationToken cancellationToken) =>
        await EditPageAsync(id, form: null, cancellationToken);

    [HttpPost]
    public async Task<IActionResult> Edit(string id, BrandFormModel form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid)
        {
            var result = await _mediator.Send(new UpdateBrandCommand(id, form.ToWriteDto()), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Brand {result.Value!.Name} saved.");
                return RedirectToAction(nameof(Index));
            }

            if (result.Error!.Code == ErrorCodes.NotFound)
            {
                return NotFound();
            }

            ModelState.AddAppError(result.Error);
        }

        return await EditPageAsync(id, form, cancellationToken);
    }

    [HttpPost]
    public async Task<IActionResult> Delete(string id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new DeleteBrandCommand(id), cancellationToken);
        if (result.IsSuccess)
        {
            Flash(FlashLevel.Success, $"Brand {result.Value!.Name} deleted.");
        }
        else if (result.Error!.Code == ErrorCodes.NotFound)
        {
            return NotFound();
        }
        else
        {
            Flash(FlashLevel.Error, result.Error.Message);
        }

        return RedirectToAction(nameof(Index));
    }

    private async Task<IActionResult> EditPageAsync(string id, BrandFormModel? form, CancellationToken cancellationToken)
    {
        var details = await _mediator.Send(new GetBrandAdminQuery(id), cancellationToken);
        if (!details.IsSuccess)
        {
            return NotFound();
        }

        return View("Edit", new BrandEditModel(form ?? BrandFormModel.From(details.Value!), details.Value!));
    }
}
