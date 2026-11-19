using System.Reflection;
using System.Text.RegularExpressions;
using LumaBeauty.Api.Areas.Admin.Controllers;
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace LumaBeauty.IntegrationTests;

/// <summary>
/// The rules the administration area is built under, as executable checks. They need no database: they read the
/// area's source (copied next to the tests, see the project file) and its compiled controllers. A new module is held
/// to them the moment it exists.
/// </summary>
public sealed partial class AdminAreaRulesTests
{
    private static readonly string SourceRoot = Path.Combine(AppContext.BaseDirectory, "admin-sources");

    private static IEnumerable<(string Name, string Text)> Sources(string folder, string pattern)
    {
        var directory = Path.Combine(SourceRoot, folder);
        Assert.True(Directory.Exists(directory), $"{directory} is missing: the project file must copy the area's source next to the tests.");
        var files = Directory.GetFiles(directory, pattern, SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        return files.Select(file => (Path.GetRelativePath(SourceRoot, file), File.ReadAllText(file)));
    }

    /// <summary>Drops comments so a rule is not tripped (or dodged) by prose: // and /* */ in C#, @* *@ in Razor.</summary>
    private static string WithoutComments(string text) =>
        LineComment().Replace(BlockComment().Replace(RazorComment().Replace(text, string.Empty), string.Empty), string.Empty);

    [GeneratedRegex(@"@\*.*?\*@", RegexOptions.Singleline)]
    private static partial Regex RazorComment();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex BlockComment();

    [GeneratedRegex(@"(?<![:""'])//[^\r\n]*")]
    private static partial Regex LineComment();

    private static string? Offences(
        IEnumerable<(string Name, string Text)> sources, string pattern, string because, RegexOptions options = RegexOptions.None)
    {
        var rule = new Regex(pattern, options | RegexOptions.CultureInvariant);
        var offences = sources
            .SelectMany(source => rule.Matches(WithoutComments(source.Text)).Select(match => $"  {source.Name}: {match.Value.Trim()}"))
            .ToList();

        return offences.Count == 0 ? null : $"{because}\n" + string.Join("\n", offences);
    }

    /// <summary>Fails with every violated rule at once, so one run shows everything to fix.</summary>
    private static void AssertNoProblems(params string?[] problems)
    {
        var found = problems.OfType<string>().ToList();
        Assert.True(found.Count == 0, string.Join("\n\n", found));
    }

    [Fact]
    public void Controllers_reach_data_only_through_application_handlers()
    {
        // Infrastructure and EF are the Api project's business (composition, the shared sign-in session), not the
        // area's: a page that needs data asks a handler, which is where transactions and rules live.
        var forbidden = new[]
        {
            @"LumaBeauty\.Infrastructure",
            @"Microsoft\.EntityFrameworkCore",
            @"Microsoft\.AspNetCore\.Identity",
            @"\b\w*DbContext\b",
            @"\b(?:UserManager|SignInManager|RoleManager)\b",
            @"\b\w+Repository\b",
            // A type that ends in Queries is a read port (IProductReadQueries). The bare word is only ever the
            // "Queries" segment of a use-case namespace (UseCases.Brands.Queries.GetBrandAdmin), so it needs a prefix.
            @"\b\w+(?:ReadQueries|Queries)\b",
            @"\bIFileStorage\b"
        };

        AssertNoProblems(Offences(
            Sources(@"Areas\Admin", "*.cs"),
            string.Join("|", forbidden),
            "Administration code must use Application handlers, not data access or Identity types. Add or extend a handler instead:"));
    }

    [Fact]
    public void Views_have_no_inline_script_handlers_javascript_urls_external_code_or_raw_html()
    {
        var views = Sources(@"Areas\Admin", "*.cshtml").ToList();

        AssertNoProblems(
            Offences(views, @"<script\b(?![^>]*\ssrc\s*=)[^>]*>", "Inline <script> is blocked by the Content-Security-Policy. Put the code in AdminAssets/js/pages and load it with <script src>:", RegexOptions.IgnoreCase),
            Offences(views, @"<[a-zA-Z][^>]*\son[a-zA-Z]+\s*=", "Inline event handlers (onclick=...) are blocked by the Content-Security-Policy. Use a data-* attribute and a delegated listener:", RegexOptions.IgnoreCase | RegexOptions.Singleline),
            Offences(views, @"(?:href|src|action|formaction)\s*=\s*[""']?\s*javascript:", "javascript: URLs are blocked by the Content-Security-Policy:", RegexOptions.IgnoreCase),
            Offences(views, @"<(?:script|link)\b[^>]*\s(?:src|href)\s*=\s*[""']?(?:https?:)?//", "Scripts and stylesheets must be served by this host (vendor them under AdminAssets/vendor):", RegexOptions.IgnoreCase),
            Offences(views, @"\bHtml\.Raw\s*\(", "Html.Raw writes unencoded markup. Let Razor encode, or build the markup in a tag helper that encodes its input:"));
    }

    [Fact]
    public void Page_scripts_and_styles_use_no_dynamic_code_html_injection_or_other_origins()
    {
        var scripts = Sources("AdminAssets", "*.js").ToList();
        var styles = Sources("AdminAssets", "*.css").ToList();

        AssertNoProblems(
            Offences(scripts, @"\beval\s*\(|\bnew\s+Function\s*\(|\bdocument\.write(?:ln)?\s*\(|\bset(?:Timeout|Interval)\s*\(\s*[""'`]", "Dynamic code is blocked by the Content-Security-Policy (no 'unsafe-eval'):"),
            Offences(scripts, @"\.(?:innerHTML|outerHTML)\s*=|\binsertAdjacentHTML\s*\(", "Build elements with the DOM API and textContent; assigning HTML invites injection:"),
            Offences(scripts, @"https?://", "Scripts talk to this host only (connect-src 'self'):"),
            Offences(styles, @"url\(\s*[""']?(?:https?:)?//|@import", "Styles load nothing from other origins:"));
    }

    private static IEnumerable<Type> ControllerTypes() =>
        typeof(AdminControllerBase).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false, IsNested: false }
                && type.Namespace == typeof(AdminControllerBase).Namespace)
            .ToList();

    private static IEnumerable<MethodInfo> Actions(Type controller) =>
        controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName && method.GetCustomAttribute<NonActionAttribute>() is null);

    private static string[] HttpMethods(MethodInfo action) =>
        action.GetCustomAttributes().OfType<IActionHttpMethodProvider>().SelectMany(provider => provider.HttpMethods).ToArray();

    [Fact]
    public void Every_controller_is_in_the_admin_area_behind_the_admin_policy()
    {
        var controllers = ControllerTypes().ToList();
        Assert.NotEmpty(controllers);

        foreach (var controller in controllers)
        {
            Assert.True(
                controller.IsSubclassOf(typeof(AdminControllerBase)),
                $"{controller.Name} must derive from AdminControllerBase, which puts it in the Admin area and behind the admin role.");
        }

        // Only these may be reached without the role, and only on these actions.
        var anonymous = ControllerTypes()
            .SelectMany(controller =>
                (controller.GetCustomAttribute<AllowAnonymousAttribute>() is not null
                    ? new[] { $"{controller.Name} (every action)" }
                    : Array.Empty<string>())
                .Concat(Actions(controller)
                    .Where(action => action.GetCustomAttribute<AllowAnonymousAttribute>() is not null)
                    .Select(action => $"{controller.Name}.{action.Name}")))
            .Distinct()
            .OrderBy(name => name)
            .ToList();

        Assert.Equal(
            new[]
            {
                "AccountController.Denied",
                "AccountController.Login",
                "AccountController.Logout",
                "ErrorController (every action)"
            },
            anonymous);
    }

    [Fact]
    public void Every_action_names_its_http_method_and_no_get_action_changes_data()
    {
        // GET and HEAD must be safe: a link, an image tag or a prefetch can trigger them from any page. Anything that
        // changes state is a POST, which the global antiforgery filter protects.
        var changesData = new Regex(
            "^(?:Delete|Remove|Archive|Restore|Activate|Deactivate|Enable|Disable|Cancel|Collect|Adjust|Save|Update|Toggle|Publish|Unpublish|Confirm|Ship|Deliver|Approve|Reject|Logout|Import|Upload|Place|Reorder|Scrape|Apply)",
            RegexOptions.CultureInvariant);

        var problems = new List<string>();
        foreach (var controller in ControllerTypes().Where(type => type != typeof(ErrorController)))
        {
            foreach (var action in Actions(controller))
            {
                var methods = HttpMethods(action);
                if (methods.Length == 0)
                {
                    problems.Add($"{controller.Name}.{action.Name} has no [HttpGet]/[HttpPost] attribute, so it answers every method.");
                }
                else if (methods.Any(method => method is "GET" or "HEAD") && changesData.IsMatch(action.Name))
                {
                    problems.Add($"{controller.Name}.{action.Name} is a GET but its name says it changes data; make it a POST.");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void Every_sidebar_entry_leads_to_a_list_page()
    {
        foreach (var controller in ControllerTypes().Where(type => type.GetCustomAttribute<AdminNavAttribute>() is not null))
        {
            var index = Actions(controller).SingleOrDefault(action => action.Name == "Index" && HttpMethods(action).Contains("GET"));
            Assert.True(index is not null, $"{controller.Name} is in the sidebar, so it needs a GET Index action to link to.");
        }
    }

    [Fact]
    public void Links_between_pages_name_controllers_and_actions_that_exist()
    {
        // Url.Action gives null for an action that does not exist, and the pages draw a link only when it is not null:
        // a typo does not fail anywhere, the link just never appears. This is the only thing that notices.
        var actionsByController = ControllerTypes().ToDictionary(
            type => type.Name[..^"Controller".Length],
            // A link names the action as the address knows it, which [ActionName] can make different from the method.
            type => Actions(type).Select(method => (Name: method.GetCustomAttribute<ActionNameAttribute>()?.Name ?? method.Name, Methods: HttpMethods(method))).ToList(),
            StringComparer.OrdinalIgnoreCase);

        var linkCalls = new Regex(@"Url\.Action\(\s*""(?<action>\w+)""\s*,\s*""(?<controller>\w+)""", RegexOptions.CultureInvariant);
        var problems = new List<string>();

        foreach (var (name, text) in Sources(@"Areas\Admin\Views", "*.cshtml"))
        {
            foreach (var call in linkCalls.Matches(WithoutComments(text)).Cast<Match>())
            {
                var controller = call.Groups["controller"].Value;
                var action = call.Groups["action"].Value;

                if (!actionsByController.TryGetValue(controller, out var actions))
                {
                    problems.Add($"  {name}: {call.Value} names no controller called {controller}.");
                }
                else if (!actions.Any(candidate =>
                             string.Equals(candidate.Name, action, StringComparison.OrdinalIgnoreCase)
                             && candidate.Methods.Contains("GET")))
                {
                    problems.Add($"  {name}: {call.Value} names no GET action {action} on {controller}Controller.");
                }
            }
        }

        AssertNoProblems(problems.Count == 0 ? null : "A page links to somewhere that does not exist:\n" + string.Join("\n", problems));
    }
}
