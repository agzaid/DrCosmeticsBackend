using LumaBeauty.Application.Administration;
using LumaBeauty.Application.UseCases.Products.Commands.CreateProduct;
using LumaBeauty.Domain.Common;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Inventory;

namespace LumaBeauty.Application.UseCases.Products.Commands.UpdateProduct;

public sealed record UpdateProductCommand(string ProductId, ProductWriteDto Input) : IRequest<Result<ProductDto>>;

public sealed class UpdateProductCommandHandler
    : IRequestHandler<UpdateProductCommand, Result<ProductDto>>
{
    private readonly IProductRepository _products;
    private readonly IInventoryRepository _inventory;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly ICurrentUser _currentUser;
    private readonly IProductReadQueries _reads;

    public UpdateProductCommandHandler(
        IProductRepository products,
        IInventoryRepository inventory,
        IUnitOfWork unitOfWork,
        IClock clock,
        ICurrentUser currentUser,
        IProductReadQueries reads)
    {
        _products = products;
        _inventory = inventory;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _currentUser = currentUser;
        _reads = reads;
    }

    public async Task<Result<ProductDto>> Handle(
        UpdateProductCommand command,
        CancellationToken cancellationToken)
    {
        var productId = command.ProductId;
        var input = command.Input;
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

        var brand = string.IsNullOrWhiteSpace(input.BrandId)
            ? null
            : await _products.FindBrandAsync(input.BrandId!, cancellationToken);

        if (brand is null)
        {
            errors["brandId"] = new[] { "Unknown brand" };
        }

        var category = string.IsNullOrWhiteSpace(input.CategoryId)
            ? null
            : await _products.FindCategoryAsync(input.CategoryId!, cancellationToken);

        if (category is null)
        {
            errors["categoryId"] = new[] { "Unknown category" };
        }

        var variants = input.Variants ?? new List<VariantWriteDto>();
        var seenSkus = new HashSet<string>(StringComparer.Ordinal);

        // A blank SKU keeps whatever the variant already has, and a new variant that arrives without one is given a
        // minted key. Resolved once here so the checks below and the write afterwards agree on the same value.
        var skus = new string[variants.Count];

        for (var i = 0; i < variants.Count; i++)
        {
            var variant = variants[i];
            var existing = variant.Id is null
                ? null
                : product.Variants.FirstOrDefault(item => item.Id == variant.Id);

            if (variant.Id is not null && existing is null)
            {
                errors[$"variants[{i}].id"] = new[] { "Variant does not belong to this product" };
                continue;
            }

            var sku = ProductVariant.NormalizeSku(variant.Sku);
            if (sku.Length == 0)
            {
                sku = existing?.Sku ?? ProductVariant.NewSku();
            }

            skus[i] = sku;

            if (!seenSkus.Add(sku))
            {
                errors[$"variants[{i}].sku"] = new[] { "Duplicate SKU in this product" };
            }

            if (variant.Stock < 0)
            {
                errors[$"variants[{i}].stock"] = new[] { "Stock cannot be negative" };
            }

            if (await _products.SkuExistsAsync(sku, existing?.Id, cancellationToken))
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
        // One price per product: every variant follows it, including those the form did not send.
        foreach (var priced in product.Variants)
        {
            priced.Price = input.Price;
        }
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
        for (var i = 0; i < variants.Count; i++)
        {
            var variant = variants[i];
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
                    Sku = skus[i],
                    ShadeName = variant.ShadeName is null
                        ? null
                        : LocalizedText.Create(variant.ShadeName.En, variant.ShadeName.Ar),
                    ShadeHex = string.IsNullOrWhiteSpace(variant.ShadeHex) ? null : variant.ShadeHex.Trim(),
                    Size = string.IsNullOrWhiteSpace(variant.Size) ? null : variant.Size.Trim(),
                    Price = product.Price,
                    Stock = variant.Stock,
                    IsActive = variant.IsActive,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
                continue;
            }

            existing.Sku = skus[i];
            existing.ShadeName = variant.ShadeName is null
                ? null
                : LocalizedText.Create(variant.ShadeName.En, variant.ShadeName.Ar);
            existing.ShadeHex = string.IsNullOrWhiteSpace(variant.ShadeHex) ? null : variant.ShadeHex.Trim();
            existing.Size = string.IsNullOrWhiteSpace(variant.Size) ? null : variant.Size.Trim();
            existing.IsActive = variant.IsActive;

            if (existing.Stock != variant.Stock)
            {
                // The form sets stock outright. The ledger still records who moved it and by how much, so the
                // stock history stays complete whichever screen the change came from.
                await _inventory.AddAdjustmentAsync(new InventoryAdjustment
                {
                    ProductId = product.Id,
                    VariantId = existing.Id,
                    Delta = variant.Stock - existing.Stock,
                    PreviousStock = existing.Stock,
                    NewStock = variant.Stock,
                    Reason = "Product form",
                    ActorId = _currentUser.Id ?? "admin",
                    OccurredAtUtc = now
                }, cancellationToken);

                existing.Stock = variant.Stock;
            }

            existing.UpdatedAtUtc = now;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var dto = await _reads.GetDetailAsync(productId, true, cancellationToken);
        return dto is null
            ? Result<ProductDto>.Fail(AppError.Of(ErrorCodes.InternalError, "The product could not be reloaded."))
            : Result<ProductDto>.Ok(dto);
    }
}
