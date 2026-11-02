using LumaBeauty.Domain.Common;
using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Inventory;

namespace LumaBeauty.Application.Administration;

public sealed class GetAdminProductsQueryHandler
{
    private readonly IProductReadQueries _reads;

    public GetAdminProductsQueryHandler(IProductReadQueries reads) => _reads = reads;

    public async Task<Result<PagedProductsDto>> HandleAsync(
        ProductSearchRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Page < 1 || request.PageSize is < 1 or > 60)
        {
            return Result<PagedProductsDto>.Fail(
                AppError.Of(ErrorCodes.InvalidPaging, "page must be >= 1 and pageSize between 1 and 60."));
        }

        var page = await _reads.SearchAsync(request, cancellationToken);
        return Result<PagedProductsDto>.Ok(page);
    }
}

public sealed class CreateProductCommandHandler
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

    public async Task<Result<ProductDto>> HandleAsync(
        ProductWriteDto input, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(input.Name?.En))
        {
            errors["name.en"] = new[] { "English name is required" };
        }

        if (string.IsNullOrWhiteSpace(input.Brand))
        {
            errors["brand"] = new[] { "Brand is required" };
        }

        if (string.IsNullOrWhiteSpace(input.Category))
        {
            errors["category"] = new[] { "Category is required" };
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

        var seenSkus = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < variants.Count; i++)
        {
            var variant = variants[i];
            var sku = ProductVariant.NormalizeSku(variant.Sku);
            if (sku.Length == 0)
            {
                errors[$"variants[{i}].sku"] = new[] { "SKU is required" };
                continue;
            }

            if (!seenSkus.Add(sku))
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

        var brand = await _products.FindBrandAsync(input.Brand!, cancellationToken);
        if (brand is null)
        {
            return Result<ProductDto>.Fail(AppError.Validation(
                new Dictionary<string, string[]> { ["brand"] = new[] { "Unknown brand" } }, "Unknown brand"));
        }

        var category = await _products.FindCategoryAsync(input.Category!, cancellationToken);
        if (category is null)
        {
            return Result<ProductDto>.Fail(AppError.Validation(
                new Dictionary<string, string[]> { ["category"] = new[] { "Unknown category" } },
                "Unknown category"));
        }

        foreach (var variant in variants)
        {
            var sku = ProductVariant.NormalizeSku(variant.Sku);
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

        var variantOrder = 0;
        foreach (var variant in variants)
        {
            entity.Variants.Add(new ProductVariant
            {
                Id = $"var-{Guid.NewGuid():N}",
                ProductId = productId,
                SortOrder = variantOrder++,
                Sku = ProductVariant.NormalizeSku(variant.Sku),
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

public sealed class UpdateProductCommandHandler
{
    private readonly IProductRepository _products;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly IProductReadQueries _reads;

    public UpdateProductCommandHandler(
        IProductRepository products, IUnitOfWork unitOfWork, IClock clock, IProductReadQueries reads)
    {
        _products = products;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _reads = reads;
    }

    public async Task<Result<ProductDto>> HandleAsync(
        string productId, ProductWriteDto input, CancellationToken cancellationToken = default)
    {
        var product = await _products.GetByIdAsync(productId, cancellationToken);
        if (product is null)
        {
            return Result<ProductDto>.Fail(AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(input.Name?.En))
        {
            errors["name.en"] = new[] { "English name is required" };
        }

        if (input.Price < 0)
        {
            errors["price"] = new[] { "Price cannot be negative" };
        }

        var brand = string.IsNullOrWhiteSpace(input.Brand)
            ? null
            : await _products.FindBrandAsync(input.Brand!, cancellationToken);

        if (brand is null)
        {
            errors["brand"] = new[] { "Unknown brand" };
        }

        var category = string.IsNullOrWhiteSpace(input.Category)
            ? null
            : await _products.FindCategoryAsync(input.Category!, cancellationToken);

        if (category is null)
        {
            errors["category"] = new[] { "Unknown category" };
        }

        var variants = input.Variants ?? new List<VariantWriteDto>();
        var seenSkus = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < variants.Count; i++)
        {
            var variant = variants[i];
            var sku = ProductVariant.NormalizeSku(variant.Sku);
            if (sku.Length == 0)
            {
                errors[$"variants[{i}].sku"] = new[] { "SKU is required" };
                continue;
            }

            if (!seenSkus.Add(sku))
            {
                errors[$"variants[{i}].sku"] = new[] { "Duplicate SKU in this product" };
            }

            var existing = variant.Id is null
                ? null
                : product.Variants.FirstOrDefault(item => item.Id == variant.Id);

            if (variant.Id is not null && existing is null)
            {
                errors[$"variants[{i}].id"] = new[] { "Variant does not belong to this product" };
                continue;
            }

            if (existing is not null && existing.Stock != variant.Stock)
            {
                errors[$"variants[{i}].stock"] = new[]
                {
                    "Use inventory adjustment to change stock on an existing variant"
                };
            }

            var exceptId = existing?.Id;
            if (await _products.SkuExistsAsync(sku, exceptId, cancellationToken))
            {
                return Result<ProductDto>.Fail(new AppError(
                    ErrorCodes.SkuAlreadyExists,
                    $"SKU '{sku}' is already in use.",
                    new Dictionary<string, string[]> { ["skus"] = new[] { $"SKU '{sku}' is already in use." } }));
            }
        }

        if (errors.Count > 0)
        {
            return Result<ProductDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        var now = _clock.UtcNow;
        product.Name = LocalizedText.Create(input.Name!.En, input.Name.Ar);
        product.BrandId = brand!.Id;
        product.CategoryId = category!.Id;
        product.SubCategory = string.IsNullOrWhiteSpace(input.SubCategory) ? null : input.SubCategory.Trim();
        product.Description = LocalizedText.Create(input.Description?.En, input.Description?.Ar);
        product.Ingredients = LocalizedText.Create(input.Ingredients?.En, input.Ingredients?.Ar);
        product.HowToUse = LocalizedText.Create(input.HowToUse?.En, input.HowToUse?.Ar);
        product.Price = input.Price;
        product.OriginalPrice = input.OriginalPrice;
        product.Rating = input.Rating;
        product.ReviewsCount = input.ReviewsCount;
        product.SkinTypes = (input.SkinType ?? new List<string>())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim().ToLowerInvariant())
            .ToList();
        product.Finish = CreateProductCommandHandler.ParseFinish(input.Finish, errors);
        product.Coverage = CreateProductCommandHandler.ParseCoverage(input.Coverage, errors);
        product.ShadeFamily = string.IsNullOrWhiteSpace(input.ShadeFamily) ? null : input.ShadeFamily.Trim();
        product.IsFeatured = input.IsFeatured;
        product.IsNewArrival = input.IsNewArrival;
        product.IsBestSeller = input.IsBestSeller;
        product.Status = string.Equals(input.Status, "archived", StringComparison.OrdinalIgnoreCase)
            ? ProductStatus.Archived
            : ProductStatus.Published;
        product.UpdatedAtUtc = now;

        if (errors.Count > 0)
        {
            return Result<ProductDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }

        product.Images.Clear();
        var sortOrder = 0;
        foreach (var url in input.Images ?? new List<string>())
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            product.Images.Add(new ProductImage
            {
                ProductId = product.Id,
                Url = url.Trim(),
                SortOrder = sortOrder++
            });
        }

        // New variants join after the existing ones, in the order the administrator listed them.
        var nextVariantOrder = product.Variants.Count == 0 ? 0 : product.Variants.Max(item => item.SortOrder) + 1;
        foreach (var variant in variants)
        {
            var existing = variant.Id is null
                ? null
                : product.Variants.FirstOrDefault(item => item.Id == variant.Id);

            if (existing is null)
            {
                product.Variants.Add(new ProductVariant
                {
                    Id = $"var-{Guid.NewGuid():N}",
                    ProductId = product.Id,
                    SortOrder = nextVariantOrder++,
                    Sku = ProductVariant.NormalizeSku(variant.Sku),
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
                continue;
            }

            existing.Sku = ProductVariant.NormalizeSku(variant.Sku);
            existing.ShadeName = variant.ShadeName is null
                ? null
                : LocalizedText.Create(variant.ShadeName.En, variant.ShadeName.Ar);
            existing.ShadeHex = string.IsNullOrWhiteSpace(variant.ShadeHex) ? null : variant.ShadeHex.Trim();
            existing.Size = string.IsNullOrWhiteSpace(variant.Size) ? null : variant.Size.Trim();
            existing.Price = variant.Price;
            existing.IsActive = variant.IsActive;
            existing.UpdatedAtUtc = now;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var dto = await _reads.GetDetailAsync(productId, true, cancellationToken);
        return dto is null
            ? Result<ProductDto>.Fail(AppError.Of(ErrorCodes.InternalError, "The product could not be reloaded."))
            : Result<ProductDto>.Ok(dto);
    }
}

public sealed class ArchiveProductCommandHandler
{
    private readonly IProductRepository _products;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly IProductReadQueries _reads;

    public ArchiveProductCommandHandler(
        IProductRepository products, IUnitOfWork unitOfWork, IClock clock, IProductReadQueries reads)
    {
        _products = products;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _reads = reads;
    }

    public async Task<Result<ProductDto>> HandleAsync(string productId, CancellationToken cancellationToken = default)
    {
        var product = await _products.GetByIdAsync(productId, cancellationToken);
        if (product is null)
        {
            return Result<ProductDto>.Fail(AppError.Of(ErrorCodes.NotFound, "The requested resource was not found."));
        }

        product.Archive(_clock.UtcNow);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var dto = await _reads.GetDetailAsync(productId, true, cancellationToken);
        return dto is null
            ? Result<ProductDto>.Fail(AppError.Of(ErrorCodes.InternalError, "The product could not be reloaded."))
            : Result<ProductDto>.Ok(dto);
    }
}
