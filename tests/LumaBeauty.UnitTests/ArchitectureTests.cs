using FluentValidation;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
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

    /// <summary>
    /// Every controller — the JSON API and the administration pages — reaches the application layer through
    /// <see cref="LumaBeauty.Application.Common.Mediation.IMediator"/>. Injecting a use-case class directly is how the
    /// layer above the application ends up knowing which concrete handler answers which screen.
    /// </summary>
    [Fact]
    public void Controllers_reach_the_application_only_through_the_mediator()
    {
        var offenders = typeof(LumaBeauty.Api.Common.ApiControllerBase).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .Where(type => typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(type))
            .SelectMany(type => type.GetConstructors())
            .SelectMany(constructor => constructor.GetParameters())
            .Where(parameter => parameter.ParameterType.Name.EndsWith("Handler", StringComparison.Ordinal))
            .Select(parameter => $"{parameter.Member.DeclaringType!.Name}({parameter.ParameterType.Name})")
            .OrderBy(description => description, StringComparer.Ordinal)
            .ToList();

        Assert.Empty(offenders);
    }

    /// <summary>
    /// A use case is found by where it lives. Each one is a request record and its handler, in a namespace that spells
    /// the aggregate, whether it reads or writes, and its own name — <c>UseCases.Brands.Commands.CreateBrand</c> — so a
    /// controller's using list reads as the list of things it can ask for, and a new use case cannot drift off-pattern.
    /// </summary>
    [Fact]
    public void Every_use_case_follows_the_layout_its_name_dictates()
    {
        const string root = "LumaBeauty.Application.UseCases.";

        var handlers = typeof(Result).Assembly.GetExportedTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false })
            .Select(type => (Handler: type, Contract: type.GetInterfaces().SingleOrDefault(contract =>
                contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))))
            .Where(pair => pair.Contract is not null)
            .ToList();

        Assert.NotEmpty(handlers);

        var offences = new List<string>();
        foreach (var (handler, contract) in handlers)
        {
            var request = contract!.GetGenericArguments()[0];
            var isQuery = request.Name.EndsWith("Query", StringComparison.Ordinal);
            if (!isQuery && !request.Name.EndsWith("Command", StringComparison.Ordinal))
            {
                offences.Add($"{request.Name}: a request is named ...Query (reads) or ...Command (writes)");
                continue;
            }

            var useCase = request.Name[..^(isQuery ? "Query" : "Command").Length];
            var folder = isQuery ? "Queries" : "Commands";
            var parts = handler.Namespace is { } ns && ns.StartsWith(root, StringComparison.Ordinal)
                ? ns[root.Length..].Split('.')
                : [];

            if (parts is not [_, var kind, var leaf] || kind != folder || leaf != useCase)
            {
                offences.Add($"{handler.FullName}: belongs in {root}<Aggregate>.{folder}.{useCase}");
            }

            if (handler.Name != request.Name + "Handler")
            {
                offences.Add($"{handler.FullName}: the handler of {request.Name} is called {request.Name}Handler");
            }

            if (request.Namespace != handler.Namespace)
            {
                offences.Add($"{request.FullName}: the request lives beside its handler, in {handler.Namespace}");
            }

            var parameter = handler.GetMethods().Single(method => method.Name == "Handle").GetParameters()[0].Name;
            var expected = isQuery ? "query" : "command";
            if (parameter != expected)
            {
                offences.Add($"{handler.FullName}.Handle: the request parameter is called '{expected}', not '{parameter}'");
            }
        }

        Assert.True(offences.Count == 0, string.Join(Environment.NewLine, offences));
    }

    [Fact]
    public void Validators_live_beside_the_use_cases_of_their_aggregate()
    {
        var offenders = typeof(Result).Assembly.GetExportedTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false, BaseType: not null })
            .Where(type => IsValidator(type.BaseType!))
            .Where(type => type.Namespace is not { } ns
                || !System.Text.RegularExpressions.Regex.IsMatch(ns, @"^LumaBeauty\.Application\.UseCases\.\w+\.Validators$"))
            .Select(type => type.FullName)
            .ToList();

        Assert.Empty(offenders);

        static bool IsValidator(Type type)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                if (current.IsGenericType && current.GetGenericTypeDefinition() == typeof(AbstractValidator<>))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
