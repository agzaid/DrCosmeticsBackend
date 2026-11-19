using LumaBeauty.Application.Administration;
using LumaBeauty.Domain.Common;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.Application.UseCases.Products.Commands.CreateProduct;

public sealed record CreateProductCommand(ProductWriteDto Input) : IRequest<Result<ProductDto>>;

public sealed class CreateProductCommandHandler
    : IRequestHandler<CreateProductCommand, Result<ProductDto>>
{
    private readonly IProductRepository _products;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly IProductReadQueries _reads;

    public CreateProductCommandHandler(
        IProductRepository products, IUnitOfWork unitOfWork, IClock clock, IProductReadQueries reads)
    {
        _products = products;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _reads = reads;
    }

    public async Task<Result<ProductDto>> Handle(
        CreateProductCommand command,
        CancellationToken cancellationToken)
    {
        var input = command.Input;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(input.Name?.En))
        {
            errors["name.en"] = new[] { "English name is required" };
        }

        if (string.IsNullOrWhiteSpace(input.BrandId))
        {
            errors["brandId"] = new[] { "Brand is required" };
        }

        if (string.IsNullOrWhiteSpace(input.CategoryId))
        {
            errors["categoryId"] = new[] { "Category is required" };
        }

        if (input.Price < 0)
        {
            errors["price"] = new[] { "Price cannot be negative" };
        }

        var variants = input.Variants ?? new List<VariantWriteDto>();
        if (variants.Count == 0)
        {
            errors["variants"] = new[] { "At least one purchasable variant is required" };
        }

        // A SKU an administrator did not type is minted here, once, and used for both the checks below and the row
        // that gets written: minting twice would hand out two different keys for the same variant.
        var skus = variants
            .Select(variant => ProductVariant.NormalizeSku(variant.Sku) is { Length: > 0 } typed
                ? typed
                : ProductVariant.NewSku())
            .ToList();

        var seenSkus = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < variants.Count; i++)
        {
            var variant = variants[i];
            if (!seenSkus.Add(skus[i]))
            {
                errors[$"variants[{i}].sku"] = new[] { "Duplicate SKU in this product" };
            }

            if (variant.Price < 0)
            {
                errors[$"variants[{i}].price"] = new[] { "Price cannot be negative" };
            }

            if (variant.Stock < 0)
            {
                errors[$"variants[{i}].stock"] = new[] { "Stock cannot be negative" };
            }
        }

        if (errors.Count > 0)
        {
            return Result<ProductDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        var brand = await _products.FindBrandAsync(input.BrandId!, cancellationToken);
        if (brand is null)
        {
            return Result<ProductDto>.Fail(AppError.Validation(
                new Dictionary<string, string[]> { ["brandId"] = new[] { "Unknown brand" } }, "Unknown brand"));
        }

        var category = await _products.FindCategoryAsync(input.CategoryId!, cancellationToken);
        if (category is null)
        {
            return Result<ProductDto>.Fail(AppError.Validation(
                new Dictionary<string, string[]> { ["categoryId"] = new[] { "Unknown category" } },
                "Unknown category"));
        }

        foreach (var sku in skus)
        {
            if (await _products.SkuExistsAsync(sku, null, cancellationToken))
            {
                return Result<ProductDto>.Fail(new AppError(
                    ErrorCodes.SkuAlreadyExists,
                    $"SKU '{sku}' is already in use.",
                    new Dictionary<string, string[]> { ["skus"] = new[] { $"SKU '{sku}' is already in use." } }));
            }
        }

        var now = _clock.UtcNow;
        var productId = $"prod-{Guid.NewGuid():N}";

        var entity = new Product
        {
            Id = productId,
            Name = LocalizedText.Create(input.Name!.En, input.Name.Ar),
            BrandId = brand.Id,
            CategoryId = category.Id,
            SubCategory = string.IsNullOrWhiteSpace(input.SubCategory) ? null : input.SubCategory.Trim(),
            Description = LocalizedText.Create(input.Description?.En, input.Description?.Ar),
            Ingredients = LocalizedText.Create(input.Ingredients?.En, input.Ingredients?.Ar),
            HowToUse = LocalizedText.Create(input.HowToUse?.En, input.HowToUse?.Ar),
            Price = input.Price,
            OriginalPrice = input.OriginalPrice,
            Rating = input.Rating,
            ReviewsCount = input.ReviewsCount,
            SkinTypes = (input.SkinType ?? new List<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value.Trim().ToLowerInvariant())
                .ToList(),
            Finish = ParseFinish(input.Finish, errors) ?? null,
            Coverage = ParseCoverage(input.Coverage, errors) ?? null,
            ShadeFamily = string.IsNullOrWhiteSpace(input.ShadeFamily) ? null : input.ShadeFamily.Trim(),
            IsFeatured = input.IsFeatured,
            IsNewArrival = input.IsNewArrival,
            IsBestSeller = input.IsBestSeller,
            Status = string.Equals(input.Status, "archived", StringComparison.OrdinalIgnoreCase)
                ? ProductStatus.Archived
                : ProductStatus.Published,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        if (errors.Count > 0)
        {
            return Result<ProductDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        var sortOrder = 0;
        foreach (var url in input.Images ?? new List<string>())
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            entity.Images.Add(new ProductImage { ProductId = productId, Url = url.Trim(), SortOrder = sortOrder++ });
        }

        for (var i = 0; i < variants.Count; i++)
        {
            var variant = variants[i];
            entity.Variants.Add(new ProductVariant
            {
                Id = $"var-{Guid.NewGuid():N}",
                ProductId = productId,
                SortOrder = i,
                Sku = skus[i],
                ShadeName = variant.ShadeName is null
                    ? null
                    : LocalizedText.Create(variant.ShadeName.En, variant.ShadeName.Ar),
                ShadeHex = string.IsNullOrWhiteSpace(variant.ShadeHex) ? null : variant.ShadeHex.Trim(),
                Size = string.IsNullOrWhiteSpace(variant.Size) ? null : variant.Size.Trim(),
                Price = variant.Price,
                Stock = variant.Stock,
                IsActive = variant.IsActive,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            });
        }

        await _products.AddAsync(entity, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var dto = await _reads.GetDetailAsync(productId, true, cancellationToken);
        return dto is null
            ? Result<ProductDto>.Fail(AppError.Of(ErrorCodes.InternalError, "The product could not be reloaded."))
            : Result<ProductDto>.Ok(dto);
    }

    internal static MakeupFinish? ParseFinish(string? value, IDictionary<string, string[]>? errors = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (Enum.TryParse<MakeupFinish>(value, true, out var parsed))
        {
            return parsed;
        }

        if (errors is not null)
        {
            errors["finish"] = new[] { "Unknown finish" };
        }

        return null;
    }

    internal static Coverage? ParseCoverage(string? value, IDictionary<string, string[]>? errors = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (Enum.TryParse<Coverage>(value, true, out var parsed))
        {
            return parsed;
        }

        if (errors is not null)
        {
            errors["coverage"] = new[] { "Unknown coverage" };
        }

        return null;
    }
}
