using LumaBeauty.Application.Common;
using LumaBeauty.Domain.Catalog;

namespace LumaBeauty.UnitTests;

public sealed class ArchitectureTests
{
    private static IEnumerable<string> References(Type type) =>
        type.Assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty);

    [Fact]
    public void Domain_does_not_depend_on_ef_aspnet_or_identity()
    {
        var references = References(typeof(Product)).ToList();

        Assert.DoesNotContain(references, name => name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
        Assert.DoesNotContain(references, name => name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
        Assert.DoesNotContain(references, name => name.Contains("Identity", StringComparison.Ordinal));
        Assert.DoesNotContain("LumaBeauty.Infrastructure", references);
    }

    [Fact]
    public void Application_does_not_depend_on_infrastructure()
    {
        var references = References(typeof(Result)).ToList();

        Assert.DoesNotContain("LumaBeauty.Infrastructure", references);
        Assert.DoesNotContain(references, name => name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
    }
}
