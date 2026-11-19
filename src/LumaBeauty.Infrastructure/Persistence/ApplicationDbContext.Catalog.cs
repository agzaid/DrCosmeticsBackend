using LumaBeauty.Domain.Catalog;
using LumaBeauty.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LumaBeauty.Infrastructure.Persistence;

public sealed partial class ApplicationDbContext
{
    private static void OwnLocalized<T>(
        OwnedNavigationBuilder<T, LocalizedText> owned, string prefix, int maxLength = 200)
        where T : class
    {
        owned.Property(text => text.En)
            .HasColumnName(prefix + "En")
            .HasMaxLength(maxLength)
            .IsRequired();
        owned.Property(text => text.Ar)
            .HasColumnName(prefix + "Ar")
            .HasMaxLength(maxLength)
            .IsRequired();
    }

    private static void ConfigureCatalog(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Category>(entity =>
        {
            entity.ToTable("Categories");
            entity.HasKey(category => category.Id);
            entity.Property(category => category.Id).HasMaxLength(64);
            entity.Property(category => category.Slug).HasMaxLength(64).IsRequired();
            entity.HasIndex(category => category.Slug).IsUnique();
            entity.OwnsOne(category => category.Name, owned => OwnLocalized(owned, "Name"));
            entity.OwnsOne(category => category.Description, owned => OwnLocalized(owned, "Description", 500));
            entity.Property(category => category.IconName).HasMaxLength(64);
            entity.Property(category => category.ImageUrl).HasMaxLength(500);
        });

        modelBuilder.Entity<Brand>(entity =>
        {
            entity.ToTable("Brands");
            entity.HasKey(brand => brand.Id);
            entity.Property(brand => brand.Id).HasMaxLength(64);
            entity.Property(brand => brand.Slug).HasMaxLength(64).IsRequired();
            entity.HasIndex(brand => brand.Slug).IsUnique();
            entity.Property(brand => brand.Name).HasMaxLength(200).IsRequired();
            entity.Property(brand => brand.Origin).HasMaxLength(120);
            entity.Property(brand => brand.LogoUrl).HasMaxLength(500);
            entity.HasIndex(brand => brand.Name).IsUnique();
        });

        modelBuilder.Entity<Product>(entity =>
        {
            entity.ToTable("Products", table =>
            {
                table.HasCheckConstraint("CK_Products_Price", "[Price] >= 0");
                table.HasCheckConstraint("CK_Products_Rating", "[Rating] >= 0 AND [Rating] <= 5");
            });

            entity.HasKey(product => product.Id);
            entity.Property(product => product.Id).HasMaxLength(64);
            entity.OwnsOne(product => product.Name, owned => OwnLocalized(owned, "Name"));
            entity.OwnsOne(product => product.Description, owned => OwnLocalized(owned, "Description", 2000));
            entity.OwnsOne(product => product.Ingredients, owned => OwnLocalized(owned, "Ingredients", 2000));
            entity.OwnsOne(product => product.HowToUse, owned => OwnLocalized(owned, "HowToUse", 2000));

            entity.Property(product => product.BrandId).HasMaxLength(64).IsRequired();
            entity.Property(product => product.CategoryId).HasMaxLength(64).IsRequired();
            entity.Property(product => product.SubCategory).HasMaxLength(120);
            entity.Property(product => product.ShadeFamily).HasMaxLength(64);
            entity.Property(product => product.Price).HasPrecision(18, 2);
            entity.Property(product => product.OriginalPrice).HasPrecision(18, 2);
            entity.Property(product => product.Rating).HasPrecision(3, 2);

            // A primitive collection is stored as a JSON array in one column and, unlike a value-converted
            // list, lets LINQ Contains translate to OPENJSON so the skin-type filter runs in SQL.
            entity.PrimitiveCollection(product => product.SkinTypes)
                .HasColumnName("SkinTypes")
                .HasMaxLength(400);

            entity.Property(product => product.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(product => product.Finish).HasConversion<string>().HasMaxLength(20);
            entity.Property(product => product.Coverage).HasConversion<string>().HasMaxLength(20);
            entity.Property(product => product.RowVersion).IsRowVersion();

            entity.HasOne(product => product.Brand)
                .WithMany(brand => brand.Products)
                .HasForeignKey(product => product.BrandId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(product => product.Category)
                .WithMany(category => category.Products)
                .HasForeignKey(product => product.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasMany(product => product.Images)
                .WithOne(image => image.Product)
                .HasForeignKey(image => image.ProductId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(product => product.Variants)
                .WithOne(variant => variant.Product)
                .HasForeignKey(variant => variant.ProductId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(product => new { product.Status, product.CategoryId });
            entity.HasIndex(product => product.BrandId);
            entity.HasIndex(product => product.CreatedAtUtc);
        });

        modelBuilder.Entity<ProductImage>(entity =>
        {
            entity.ToTable("ProductImages");
            entity.HasKey(image => image.Id);
            entity.Property(image => image.Url).HasMaxLength(500).IsRequired();
            entity.HasIndex(image => image.ProductId);
        });

        modelBuilder.Entity<ProductVariant>(entity =>
        {
            entity.ToTable("ProductVariants", table =>
            {
                table.HasCheckConstraint("CK_ProductVariants_Stock", "[Stock] >= 0");
                table.HasCheckConstraint("CK_ProductVariants_Price", "[Price] >= 0");
            });

            entity.HasKey(variant => variant.Id);
            entity.Property(variant => variant.Id).HasMaxLength(64);
            entity.Property(variant => variant.ProductId).HasMaxLength(64).IsRequired();

            // Machine key: binary collation so "abc" and "ABC" cannot collide after normalisation.
            entity.Property(variant => variant.Sku)
                .HasMaxLength(64)
                .UseCollation(MachineKeyCollation)
                .IsRequired();
            entity.HasIndex(variant => variant.Sku).IsUnique();

            entity.OwnsOne(variant => variant.ShadeName, owned => OwnLocalized(owned, "ShadeName", 120));
            entity.Property(variant => variant.ShadeHex).HasMaxLength(16);
            entity.Property(variant => variant.Size).HasMaxLength(64);
            entity.Property(variant => variant.Price).HasPrecision(18, 2);
            entity.Property(variant => variant.RowVersion).IsRowVersion();
            entity.HasIndex(variant => variant.ProductId);
        });
    }
}
