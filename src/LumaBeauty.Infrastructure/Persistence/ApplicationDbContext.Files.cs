using LumaBeauty.Domain.Files;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Persistence;

public sealed partial class ApplicationDbContext
{
    /// <summary>
    /// The schema that holds the records of uploaded files. Everything else is in <c>dbo</c>; keeping file metadata in
    /// its own schema lets it be granted, backed up and, later, moved on its own.
    /// </summary>
    public const string DocumentSchema = "document";

    private static void ConfigureFiles(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StoredFile>(entity =>
        {
            entity.ToTable("Files", DocumentSchema, table =>
            {
                table.HasCheckConstraint("CK_Files_Kind", "[Kind] IN ('Image', 'Document')");
                table.HasCheckConstraint("CK_Files_SizeBytes", "[SizeBytes] > 0");
            });

            entity.HasKey(file => file.Id);
            // The id is chosen before the insert: the file on disk is named after it.
            entity.Property(file => file.Id).ValueGeneratedNever();
            entity.Property(file => file.Kind).HasConversion<string>().HasMaxLength(20);
            entity.Property(file => file.OriginalName).HasMaxLength(255).IsRequired();
            entity.Property(file => file.StoredName).HasMaxLength(64).IsRequired();
            entity.Property(file => file.ContentType).HasMaxLength(100).IsRequired();
            // An identity user id (nvarchar(450)), like every other table that names an account.
            entity.Property(file => file.UploadedBy).HasMaxLength(450);
        });
    }
}
