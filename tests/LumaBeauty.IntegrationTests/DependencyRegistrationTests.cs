using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// Handlers, repositories and read queries are registered by convention (see the infrastructure's
/// <c>AddLumaBeautyInfrastructure</c>), so a forgotten implementation or a misnamed class shows up here rather than as a
/// failure on the first request that needs it.
/// </summary>
public sealed class DependencyRegistrationTests : ApiTestBase
{
    public DependencyRegistrationTests(LumaBeautyApiFixture fixture) : base(fixture)
    {
    }

    [Fact]
    public void Every_use_case_handler_can_be_created()
    {
        using var scope = Fixture.Services.CreateScope();

        var contracts = typeof(IUnitOfWork).Assembly.GetExportedTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .SelectMany(type => type.GetInterfaces())
            .Where(contract => contract.IsGenericType
                && contract.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
            .Distinct()
            .ToList();

        Assert.NotEmpty(contracts);
        foreach (var contract in contracts)
        {
            Assert.NotNull(scope.ServiceProvider.GetRequiredService(contract));
        }
    }

    [Fact]
    public void Every_repository_and_read_query_interface_has_an_implementation()
    {
        using var scope = Fixture.Services.CreateScope();
        var contracts = typeof(IUnitOfWork).Assembly.GetExportedTypes()
            .Where(type => type.IsInterface && (type.Name.EndsWith("Repository", StringComparison.Ordinal)
                || type.Name.EndsWith("Queries", StringComparison.Ordinal)))
            .ToList();

        Assert.NotEmpty(contracts);
        foreach (var contract in contracts)
        {
            Assert.NotNull(scope.ServiceProvider.GetRequiredService(contract));
        }
    }
}
