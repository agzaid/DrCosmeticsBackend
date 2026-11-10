using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Promotions;
using LumaBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>A save over a row someone else changed meanwhile must say so, and write nothing.</summary>
public sealed class ConcurrencyConflictTests : ApiTestBase
{
    public ConcurrencyConflictTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public async Task A_save_over_a_row_changed_in_the_meantime_is_refused_and_writes_nothing()
    {
        var code = $"RACE{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        using var scope = Fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        db.DiscountCodes.Add(new DiscountCode
        {
            Code = code,
            Type = DiscountType.Fixed,
            Value = 10m,
            ExpiryDateUtc = DateTime.UtcNow.AddDays(30),
            CreatedAtUtc = DateTime.UtcNow
        });
        await unitOfWork.SaveChangesAsync();

        // This page loaded the coupon...
        var loaded = await db.DiscountCodes.SingleAsync(discount => discount.Code == code);

        // ...then somebody else changed it...
        await ExecuteSqlAsync("UPDATE DiscountCodes SET Value = 15 WHERE Code = @code", ("@code", code));

        // ...so this page's save must not overwrite their change.
        loaded.Value = 99m;
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => unitOfWork.SaveChangesAsync());

        Assert.Equal(15m, await ScalarAsync<decimal>("SELECT Value FROM DiscountCodes WHERE Code = @code", ("@code", code)));
    }
}
