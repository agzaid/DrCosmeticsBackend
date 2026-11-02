using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Persistence;

public sealed partial class ApplicationDbContext
{
    private static void ConfigureIdentityModel(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Identity.ApplicationUser>(entity =>
        {
            entity.Property(user => user.FullName).HasMaxLength(200).IsRequired();
            entity.Property(user => user.MobileNumber).HasMaxLength(32);
        });
    }
}
