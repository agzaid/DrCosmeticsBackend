using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Categories;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.UseCases.Categories.Commands.CreateCategory;
using LumaBeauty.Application.UseCases.Categories.Commands.DeleteCategory;
using LumaBeauty.Application.UseCases.Categories.Commands.UpdateCategory;
using LumaBeauty.Application.UseCases.Categories.Queries.GetCategoriesAdmin;
using LumaBeauty.Application.UseCases.Categories.Queries.GetCategoryAdmin;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// Product categories: the list with how many products each holds, the create and edit form (slug, English and Arabic
/// names and descriptions, icon, image), and delete, which only works for a category no product is in. The storefront's
/// category list (and its navigation) reads the same rows, so a change here shows there at once.
/// </summary>
[AdminNav("Categories", "tags", 120, Group = "Catalog")]
public sealed class CategoriesController : AdminControllerBase
{
    private readonly IMediator _mediator;

    public CategoriesController(IMediator mediator) => _mediator = mediator;

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        View(new CategoryIndexModel(await _mediator.Send(new GetCategoriesAdminQuery(), cancellationToken)));

    [HttpGet]
    public IActionResult Create() => View(new CategoryFormModel());

    [HttpPost]
    public async Task<IActionResult> Create(CategoryFormModel form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid)
        {
            var result = await _mediator.Send(new CreateCategoryCommand(form.ToWriteDto()), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Category {result.Value!.Name.En} created.");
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
    public async Task<IActionResult> Edit([FromRoute] string id, CategoryFormModel form, CancellationToken cancellationToken)
    {
        // The slug cannot be changed and the address carries the category's key, not its slug: the form keeps whatever
        // slug it was rendered with and the handler ignores it.
        ModelState.Remove(nameof(CategoryFormModel.Slug));

        if (ModelState.IsValid)
        {
            var result = await _mediator.Send(new UpdateCategoryCommand(id, form.ToWriteDto()), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Category {result.Value!.Name.En} saved.");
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
        var result = await _mediator.Send(new DeleteCategoryCommand(id), cancellationToken);
        if (result.IsSuccess)
        {
            Flash(FlashLevel.Success, $"Category {result.Value!.Name.En} deleted.");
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

    private async Task<IActionResult> EditPageAsync(string id, CategoryFormModel? form, CancellationToken cancellationToken)
    {
        var details = await _mediator.Send(new GetCategoryAdminQuery(id), cancellationToken);
        if (!details.IsSuccess)
        {
            return NotFound();
        }

        var category = details.Value!;
        if (form is not null)
        {
            form.Slug = category.Slug;
        }

        return View("Edit", new CategoryEditModel(form ?? CategoryFormModel.From(category), category));
    }
}
