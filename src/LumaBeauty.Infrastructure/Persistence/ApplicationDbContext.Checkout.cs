using LumaBeauty.Domain.Checkout;
using Microsoft.EntityFrameworkCore;

namespace LumaBeauty.Infrastructure.Persistence;

public sealed partial class ApplicationDbContext
{
    private static void ConfigureCheckout(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CheckoutIdempotency>(entity =>
        {
            entity.ToTable("CheckoutIdempotency");
            entity.HasKey(record => record.Id);
            entity.Property(record => record.Id).HasMaxLength(64);
            entity.Property(record => record.Scope)
                .HasMaxLength(128)
                .UseCollation(MachineKeyCollation)
                .IsRequired();
            entity.Property(record => record.Key)
                .HasMaxLength(64)
                .UseCollation(MachineKeyCollation)
                .IsRequired();
            entity.Property(record => record.Fingerprint).HasMaxLength(128).IsRequired();
            entity.Property(record => record.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(record => record.OrderId).HasMaxLength(64);

            entity.HasIndex(record => new { record.Scope, record.Key }).IsUnique();
            entity.HasIndex(record => record.CreatedAtUtc);
        });

        modelBuilder.Entity<GuestSession>(entity =>
        {
            entity.ToTable("GuestSessions");
            entity.HasKey(session => session.Id);
            entity.Property(session => session.Id).HasMaxLength(64);
            entity.Property(session => session.SecretHash)
                .HasMaxLength(128)
                .UseCollation(MachineKeyCollation)
                .IsRequired();
            entity.HasIndex(session => session.SecretHash).IsUnique();
            entity.HasIndex(session => session.ExpiresAtUtc);
        });
    }
}
