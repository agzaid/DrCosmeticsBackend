using LumaBeauty.Application.Administration;
using LumaBeauty.Application.UseCases.Categories.Commands.CreateCategory;
using LumaBeauty.Application.UseCases.Categories.Validators;

namespace LumaBeauty.UnitTests;

public sealed class CategoryValidatorTests
{
    /// <summary>
    /// A body that leaves out the whole <c>name</c> and <c>description</c> objects is an input mistake like any other:
    /// it is refused with the fields that are missing, never a crash inside the validator.
    /// </summary>
    [Fact]
    public async Task A_category_that_arrives_without_its_name_and_description_is_refused_not_crashed()
    {
        var command = new CreateCategoryCommand(new CategoryWriteDto(
            "slug", Name: null, Description: null, "Gem", "/media/0123456789abcdef0123456789abcdef.png", Active: true));

        var result = await new CreateCategoryCommandValidator().ValidateAsync(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == "name.en");
        Assert.Contains(result.Errors, error => error.PropertyName == "name.ar");
    }
}
