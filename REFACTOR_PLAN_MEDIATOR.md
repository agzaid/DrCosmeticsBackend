# LumaBeauty — Controller / Mediator / Validator / UoW Refactor Plan

> **Status: implemented.** Phases 1–7 are in the tree, and the use cases follow the reference layout (§13.4). Final
> state: 83 use cases, 20 controllers, 0 `HandleAsync`, 537 unit + 902 integration tests green. This document is kept
> as the architecture record: the reference behaviour it describes (KACCC) and the reasons for each LumaBeauty
> decision still hold.
>
> Decisions taken during implementation are recorded in §13 below — read it before extending the validation pattern
> or adding a use case. Where the folder layout in §12.2 and the file layout in §7 differ from §13.4, §13.4 is what
> the tree looks like. §14 records the files feature (images and documents, the `document` schema, localized messages),
> which replaced the `POST /api/v1/admin/images` route that §9.5 describes.

**Audience:** the implementing agent. Execute phases **in order**. Every phase ends with a
**verification gate** — do not start the next phase until the gate passes.

**Reference architecture studied:** `D:/Programming/adree projects/Adree new version`
(KACCC), specifically `APIs/KACCC.Admin.Api/Controllers/Library/BooksController.cs` and
its supporting kernel.

**Target repository:** `D:/Programming/luma-beauty/backend` (.NET 10, `net10.0`).

---

## 0. How to read this document

| Marker | Meaning |
|---|---|
| **CREATE** | New file. Content is given verbatim — copy it exactly. |
| **EDIT** | Existing file. The exact before/after is given. |
| **DELETE** | Remove the file after its callers are migrated. |
| **GATE** | Build/test command that must pass before continuing. |
| **DO NOT** | A hard prohibition. Violating it breaks production behaviour. |

Commands in this document are run from `D:/Programming/luma-beauty/backend`.

### The kernel code in this document is verified, not sketched

`Mediator` (§5.5), `ResultFailure<TResponse>` (§6.3) and `ValidationBehavior<,>` (§6.4) were
compiled verbatim against `net10.0` with `TreatWarningsAsErrors=true`, FluentValidation 12.1.1
and `BuildServiceProvider(validateScopes: true)`, then exercised. All fourteen checks passed:

```
Result<T> + validator
  PASS  an empty name is refused
  PASS  the code is ValidationFailed
  PASS  the field key is camel-cased to 'name'
  PASS  the message survives
  PASS  a valid command reaches its handler
non-generic Result + validator
  PASS  a Result (non-generic) use case can also refuse
  PASS  its field errors survive too
  PASS  a valid Result command runs
bare response, no validator
  PASS  a non-Result query with no validator still dispatches
positional deconstruction
  PASS  var (id, input) = command works
invoker cache
  PASS  1000 cached sends without error
cancellation reaches the handler
  PASS  the token passed to Send is the token the handler sees
validator on a non-Result use case
  PASS  it throws InvalidOperationException, not NullReferenceException
  PASS  the message names the offending request
```

**Copy those three files character for character.** Two details are easy to "improve" into bugs:

1. `BindingFlags.DeclaredOnly` in `ResultFailure`. `Result<T>.Fail` hides `Result.Fail` with an
   identical signature; without `DeclaredOnly`, reflection finds both and throws
   `AmbiguousMatchException` at the first validation failure.
2. `GetServices<IPipelineBehavior<TRequest, TResponse>>()` is resolved **per send**, from the
   request's scope. Behaviours are scoped because validators may inject scoped read queries.
   Caching the behaviour array in a static would capture a disposed scope's services.

---

## 1. The reference architecture — what the KACCC `BooksController` actually does

### 1.1 The controller (verbatim shape)

```csharp
[ApiController]
[Authorize]
[Route("api/admin/books")]
public class BooksController : BaseApiController
{
    private readonly IMediator _mediator;                 // ← ONE dependency. Nothing else.

    public BooksController(IMediator mediator)
    {
        _mediator = mediator;
    }

    [HttpPost("search")]
    [RequirePermission(LibraryPermissions.BooksPermissions.View)]
    [SwaggerOperation(OperationId = "SearchBooks")]
    [ProducesResponseType(typeof(PagedApiResponse<IReadOnlyList<BookListItemResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Search(
        [FromBody] GetAllBooksPaginatedRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetAllBooksPaginatedQuery(
            request.SearchTerm,
            request.IsActive,
            request.AuthorIds,
            request.CategoryIds,
            request.TagIds,
            request.Page,
            request.PageSize), cancellationToken);

        return Paginated(result.Items, request.Page, request.PageSize, result.TotalCount);
    }

    [HttpPut("{id:long}")]
    [RequirePermission(LibraryPermissions.BooksPermissions.Update)]
    [ProducesResponseType(typeof(ApiResponse<CreateOrUpdateBookResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(
        long id,
        [FromBody] CreateOrUpdateBookRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new UpdateBookCommand(id, request), cancellationToken);
        return OkResponse(result);
    }
}
```

**The five properties worth copying:**

1. **One dependency.** The controller injects `IMediator` and nothing else. 11 endpoints, 1 field.
2. **No logic.** Each action is: build a request record → `await _mediator.Send(record, ct)` →
   wrap the answer in a response helper. No `if`, no mapping, no data access, no `try`.
3. **Route data + body are merged by the controller, not by the binder.** `Update(long id, [FromBody] req)`
   becomes `new UpdateBookCommand(id, request)`. The use case receives one complete object.
4. **The HTTP surface (`...Request` / `...Response` records) is separate from the use-case
   contract (`...Command` / `...Query`).** The controller is the only place that knows both.
5. **The base class owns the response shape.** `OkResponse(x)` / `Paginated(items, page, size, total)`.

### 1.2 The mediator (KACCC kernel, verbatim)

```csharp
// Kernel/KACCC.SharedKernel/Mediation/IRequest.cs
public interface IRequest { }
public interface IRequest<TResult> : IRequest { }
public readonly struct NoResult { public static readonly NoResult Instance = new(); }

// Kernel/KACCC.SharedKernel/Mediation/IRequestHandler.cs
public interface IRequestHandler<in TRequest, TResult>
    where TRequest : IRequest<TResult>
{
    Task<TResult> Handle(TRequest request, CancellationToken cancellationToken = default);
}

// Kernel/KACCC.SharedKernel/Mediation/IMediator.cs
public interface IMediator : IPublisher
{
    Task<TResult> Send<TResult>(IRequest<TResult> request);
    Task<TResult> Send<TResult>(IRequest<TResult> command, CancellationToken ct);
}
```

Contracts live in the **dependency-free kernel**; the implementation lives in the
**infrastructure** project and is registered by assembly scan:

```csharp
services.AddScoped<IMediator, Mediator>();
foreach (var assembly in assemblies)
    foreach (var (impl, service) in FindClosed(typeof(IRequestHandler<,>), assembly))
        services.AddScoped(service, impl);
```

### 1.3 The use-case file (command **and** handler in one file)

```csharp
// UseCases/Books/Commands/CreateBook/CreateBookCommand.cs
public record CreateBookCommand(CreateOrUpdateBookRequest Request) : IRequest<CreateOrUpdateBookResponse>;

public sealed class CreateBookHandler : IRequestHandler<CreateBookCommand, CreateOrUpdateBookResponse>
{
    private readonly IBookReadStore _bookReadStore;
    private readonly IBookWriteStore _bookWriteStore;
    private readonly ILibraryDbContext _dbContext;        // ← the unit of work
    private readonly IMediator _mediator;                 // ← handlers may call other use cases

    public async Task<CreateOrUpdateBookResponse> Handle(CreateBookCommand command, CancellationToken ct = default)
    {
        var request = command.Request;

        var validator = new CreateOrUpdateBookValidator(_bookReadStore);
        var validationResult = await validator.ValidateAsync(request, ct);
        if (!validationResult.IsValid)
            throw new LibraryValidationException(validationResult.Errors.Select(e => e.ErrorCode));

        var book = await _bookWriteStore.CreateBookAsync(request, request.SaveAsDraft, ct);
        await MarkDocumentsAsUsedAsync(request, ct);
        await GenerateAndStoreQrCodeAsync(book, ct);

        await _dbContext.SaveChangesAsync(ct);            // ← ONE save, owned by the handler

        return new CreateOrUpdateBookResponse(book.Id);
    }
}
```

**The property worth copying:** the handler owns the transaction boundary. Stores stage
changes; the handler calls `SaveChangesAsync` exactly once at the end.

### 1.4 Persistence contracts (reference)

```csharp
public interface IReadStore<TEntity, TKey> where TEntity : class
{
    Task<TEntity?> GetByIdAsync(TKey id, CancellationToken ct = default);
    Task<bool> ExistsAsync(TKey id, CancellationToken ct = default);
    Task<TEntity?> GetByIdIncludeAsync(TKey id, Func<IQueryable<TEntity>, IQueryable<TEntity>> include, CancellationToken ct = default);
    IQueryable<TEntity> Query();          // AsNoTracking
    IQueryable<TEntity> QueryTracking();
}

public interface IWriteStore<TEntity, TKey> where TEntity : class
{
    Task CreateAsync(TEntity entity, CancellationToken ct = default);
    Task UpdateAsync(TEntity entity, CancellationToken ct = default);
    Task RemoveAsync(TEntity entity, CancellationToken ct = default);
}

public interface IDbContext     // the unit of work
{
    Task<int> SaveChangesAsync(CancellationToken ct = default);
    Task BeginTransactionAsync(CancellationToken ct = default);
    Task CommitTransactionAsync(CancellationToken ct = default);
    Task RollbackTransactionAsync(CancellationToken ct = default);
}
```

Module-specific stores extend the generics: `IBookReadStore : IReadStore<Book, long>`
adds `GetAllBooksPaginatedAsync`, `IsTranslationNameExistsAsync`, … .

### 1.5 What the reference does **badly** — do not copy these

| Reference behaviour | Why it is wrong | What this plan does instead |
|---|---|---|
| `Mediator.Send` resolves the handler via `dynamic` | Runtime binder allocation + dispatch on every request; no AOT; swallows arity mistakes until runtime | Cached generic invoker, zero `dynamic` |
| `Send<T>(request)` overload passes `CancellationToken.None` | Silently discards cancellation | Only the `CancellationToken` overload exists |
| Validators are `new`-ed inside each handler | 79 copies of the same five lines; validators cannot be unit-tested independently of the handler | One `ValidationBehavior` in the pipeline, validators injected |
| Validation failure **throws** | Loses per-field errors; a thrown 400 cannot populate `ModelState` for a Razor form | Validation failure **returns** `Result<T>.Fail(AppError.Validation(fields))` |
| `GlobalExceptionHandler` greps SQL Server error text and hard-codes a Library index name in the shared API layer | Module leak + locale-dependent string parsing | Keep LumaBeauty's existing `Result`/`AppError` flow |
| No `IUnitOfWork` at all | `IDbContext` leaks `DbSet<T>` into the application layer | LumaBeauty already has a proper `IUnitOfWork` — keep it |

---

## 2. LumaBeauty today — verified facts

Read these before touching anything. Every claim below was checked against the source.

### 2.1 Projects

```
backend/
├── src/LumaBeauty.Domain/          no package references at all
├── src/LumaBeauty.Application/     → Domain only
├── src/LumaBeauty.Infrastructure/  → Application, Domain; owns EF Core 10.0.14, Identity, MailKit, Puppeteer
├── src/LumaBeauty.Api/             → Application, Infrastructure
├── tests/LumaBeauty.UnitTests/     xUnit 2.9.3, built-in Assert, no mocking library
└── tests/LumaBeauty.IntegrationTests/  WebApplicationFactory against a real SQL Server
```

### 2.2 What already exists (do **not** re-invent)

| Concept | Where | Verdict |
|---|---|---|
| `IUnitOfWork` | `Application/Common/Abstractions.cs:19` | **EXISTS** — `Task<int> SaveChangesAsync(ct)` |
| `UnitOfWork` | `Infrastructure/Persistence/UnitOfWork.cs` | **EXISTS** — translates `DbUpdateConcurrencyException` → `ConcurrencyConflictException` |
| `ITransactionRunner` | `Application/Common/Abstractions.cs:36` | **EXISTS** — retry-before-COMMIT, `verifyCommitted` probe |
| Repositories | `Application/Common/Repositories.cs` + `Infrastructure/Repositories/` | **EXISTS** — specific interfaces (`IProductRepository`, `IOrderRepository`, `IBrandRepository`, …). No generic `IRepository<T>`. |
| Read queries (CQRS-lite) | `Application/Common/Dtos.cs` + `Infrastructure/ReadQueries/` | **EXISTS** — `IProductReadQueries`, `IOrderReadQueries`, … |
| `Result<T>` / `AppError` / `ErrorCodes` | `Application/Common/Result.cs` | **EXISTS** — 34 error codes |
| Handlers | 79 classes in 25 files under `Application/` | **EXIST** — plain classes with `HandleAsync`, **no interface** |
| Problem-details mapping | `Api/Common/ApiResults.cs` | **EXISTS** — RFC 7807 `application/problem+json` |
| Validation idiom | `Application/Common/AddressValidator.cs` | **EXISTS** — hand-rolled `Dictionary<string, string[]>` |
| Mediator | — | **MISSING** |
| FluentValidation | — | **MISSING** |
| API base controller / response envelope | — | **MISSING** (`AdminControllerBase` is MVC-only) |

### 2.3 The two HTTP surfaces

**A. Storefront JSON API — Minimal API, 5 files, `/api/v1`**

```
Api/Endpoints/AuthEndpoints.cs       csrf, register, login, logout, me, forgot/reset password, guest-session
Api/Endpoints/CatalogEndpoints.cs    products, products/{id}, categories, brands, banners
Api/Endpoints/CheckoutEndpoints.cs   quote, orders, orders/{id}, cancel, attempts/{key}
Api/Endpoints/CustomerEndpoints.cs   orders history, addresses, wishlist   [RequireAuthorization("Customer")]
Api/Endpoints/AdminEndpoints.cs      /api/v1/admin/*                        [RequireAuthorization("Admin")]
```

Each lambda constructor-injects the concrete handler class:

```csharp
group.MapGet("/products/{id}", async (
    string id,
    HttpContext context,
    GetProductDetailsQueryHandler handler,          // ← the thing to remove
    CancellationToken cancellationToken) =>
{
    var result = await handler.HandleAsync(id, cancellationToken);
    return ApiResults.From(result, context);
}).WithName("GetProductDetails");
```

**B. Admin panel — server-rendered MVC + Razor, 15 files, `/admin`**

```csharp
[AdminNav("Brands", "award", 110, Group = "Catalog")]
public sealed class BrandsController : AdminControllerBase
{
    private readonly GetBrandsAdminQueryHandler _list;      // ← 6 handler fields
    private readonly GetBrandAdminQueryHandler _details;
    private readonly CreateBrandCommandHandler _create;
    private readonly UpdateBrandCommandHandler _update;
    private readonly DeleteBrandCommandHandler _delete;
    private readonly UploadImageCommandHandler _upload;
    // ... 6-parameter constructor ...

    [HttpPost]
    public async Task<IActionResult> Create(BrandFormModel form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid && await StoreLogoAsync(form, cancellationToken))
        {
            var result = await _create.HandleAsync(form.ToWriteDto(), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Brand {result.Value!.Name} created.");
                return RedirectToAction(nameof(Index));
            }
            ModelState.AddAppError(result.Error!);
        }
        return View(form);
    }
}
```

`ProductsController` is the worst case: **8** injected handler classes, 315 lines.

### 2.4 Three handlers inject other handlers (these must switch to `IMediator`)

| Consumer | Injects |
|---|---|
| `PreviewAdminOrderQueryHandler` (`Administration/AdminOrderEntryHandlers.cs:34`) | `QuoteCheckoutQueryHandler` |
| `ExportReportQueryHandler` (`Administration/ReportExport.cs:16-19`) | `GetSalesReportQueryHandler`, `GetProductSalesReportQueryHandler`, `GetCouponReportQueryHandler`, `GetStockReportQueryHandler` |
| `AdminLoginCommandHandler` (`Auth/AuthHandlers.cs:115`) | `LoginCommandHandler` |

### 2.5 Convention-based DI (two reflection scans, both pinned by tests)

`Infrastructure/DependencyInjection.cs`:

```csharp
// Every public Application class whose name ends in "Handler" → AddScoped(type) as itself
private static void RegisterHandlers(IServiceCollection services)
{
    foreach (var type in typeof(IUnitOfWork).Assembly.GetExportedTypes())
        if (type is { IsClass: true, IsAbstract: false } && type.Name.EndsWith("Handler", StringComparison.Ordinal))
            services.AddScoped(type);
}

// Every public class in Infrastructure.Repositories / Infrastructure.ReadQueries
// → AddScoped(contract, type) for each Application-assembly interface it implements
private static void RegisterDataAccess(IServiceCollection services) { /* ... */ }
```

### 2.6 Tests that will break and must be updated as part of the work

| Test | File | Why it breaks |
|---|---|---|
| `Every_application_handler_can_be_created` | `IntegrationTests/DependencyRegistrationTests.cs:18` | Handlers stop being registered as themselves |
| `Application_does_not_depend_on_infrastructure` | `UnitTests/ArchitectureTests.cs:24` | Will stay green **only if** the mediator contracts and `ValidationBehavior` take no EF / Infrastructure reference |
| ~62 integration test classes | `IntegrationTests/*.cs` | Must stay green **unchanged** — they are the contract |

---

## 3. Target architecture — decisions

### 3.1 Decision table

| # | Decision | Rationale |
|---|---|---|
| D1 | **Custom mediator**, not MediatR | Matches the reference. MediatR 13+ is commercially licensed. A 120-line kernel has no licence, no version risk, and no reflection at steady state. |
| D2 | Contracts in `Application/Common/Mediation/`, implementation in `Infrastructure/Mediation/` | Keeps `ArchitectureTests.Application_does_not_depend_on_infrastructure` green. Mirrors KACCC's SharedKernel/Infrastructure.Shared split. |
| D3 | **No `dynamic`.** Dispatch through a cached closed-generic invoker | Removes the reference's per-request runtime-binder cost. |
| D4 | **One pipeline behaviour slot** (`IPipelineBehavior<,>`); `ValidationBehavior` is the only one registered | The reference has none and pays for it with 79 duplicated validation blocks. One slot is the minimum that removes the duplication. |
| D5 | **Validation failures are `Result<T>.Fail`, never exceptions** | `AppError.Fields` carries per-field messages that the Razor admin turns into `ModelState` entries and the SPA reads from `problem.errors`. Throwing would destroy both. **This is the single most important rule in this document.** |
| D6 | Handlers **keep their current class names** (`CreateBrandCommandHandler`, not KACCC's `CreateBrandHandler`) | 79 renames buy nothing. The request record carries the use-case identity. |
| D7 | Request record lives **immediately above** its handler **in the same file** | This is the KACCC property that matters (command and handler adjacent). Zero file moves. Per-use-case folders are an optional post-green `git mv` pass — see §12.2. |
| D8 | Minimal APIs become `[ApiController]` controllers over `ApiControllerBase` | "Controllers" is the explicit ask. Attribute routing keeps the URLs identical. |
| D9 | **Wire format is frozen.** No `ApiResponse<T>` envelope on `/api/v1` | `FrontEnd/src/api/httpClient.ts:200` returns `payload as T` — bare JSON. Adding an envelope breaks every call site and every e2e test. Envelope work is gated in §12.1. |
| D10 | Keep LumaBeauty's `IUnitOfWork` + specific repositories; do **not** introduce `IReadStore<T,TKey>`/`IWriteStore<T,TKey>` | The existing specific interfaces encode guarded, race-free statements (`TryDeleteAsync`, `TryDeductStockAsync`) that a generic CRUD store cannot express. Replacing them would reintroduce the races those methods were written to close. |
| D11 | Repositories that currently save internally **keep saving internally** where the save is part of a guarded statement | `IBrandRepository.TryAddAsync` returns `false` when the database refuses a duplicate — that answer only exists because the save happens inside. Hoisting it into the handler would turn a handled duplicate into an unhandled exception and break `AdminBrandPageTests`. |

### 3.2 Deviations from the reference, stated plainly

| KACCC | LumaBeauty target | Reason |
|---|---|---|
| `Send<T>(request)` + `Send<T>(request, ct)` | `Send<T>(request, ct)` only | The token-less overload passes `CancellationToken.None`. |
| Validation throws `LibraryValidationException` | Validation returns `Result<T>.Fail` | D5. |
| `IDbContext` with `DbSet<T>` in the application layer | `IUnitOfWork.SaveChangesAsync` only | `ArchitectureTests` forbids EF types in `Application`. |
| `IReadStore<T,TKey>` / `IWriteStore<T,TKey>` | Existing specific repository interfaces | D10. |
| `ApiResponse<T>` / `PagedApiResponse<T>` envelope | RFC 7807 problem+json, bare JSON success bodies | D9. |
| `[RequirePermission("...")]` + claim-based policy provider | `[Authorize(Policy = "Admin")]` / `"Customer"` | LumaBeauty has roles, not fine-grained permissions. Adding a permission system is out of scope. |
| One folder per use case | Request record above its handler in the existing file | D7. |

---

## 4. Hard invariants — must hold after **every** phase

**DO NOT** break any of these. Each one is load-bearing and covered by a test.

1. **`/api/v1` response bodies and status codes are byte-identical.**
   Success = bare JSON (or the exact anonymous object currently returned).
   Failure = `application/problem+json` built by `ApiResults.BuildPayload`.
2. **`UtcDateTimeJsonConverter` applies to every JSON response.** It is currently registered
   only through `ConfigureHttpJsonOptions`, which MVC controllers **do not read**. See Phase 5 step 5.2.
3. **`LumaBeauty.Application` references neither `LumaBeauty.Infrastructure` nor `Microsoft.EntityFrameworkCore*`.**
   (`UnitTests/ArchitectureTests.cs`)
4. **`LumaBeauty.Domain` references no EF, no ASP.NET, no Identity.**
5. **Antiforgery stays enforced exactly once per unsafe request.**
   MVC: global `AutoValidateAntiforgeryTokenAttribute`. `/api`: `AntiforgeryValidationMiddleware`.
6. **Rate-limit policies `"auth"` and `"checkout"` stay attached to the same routes.**
7. **Guarded repository statements keep their semantics.** `TryDeleteAsync`, `TryDeductStockAsync`,
   `TryAdjustStockAsync`, `TryMarkCancelled`, `TryTransitionStatus`, `TryCollectPayment` are
   single guarded statements. **DO NOT** split them into read-then-write.
8. **`ITransactionRunner` keeps its retry contract.** Retry only before COMMIT; after COMMIT use
   `verifyCommitted` or raise `CommitOutcomeUnknownException`.
9. **No new EF migration.** This refactor changes no schema. `db/LumaBeauty.sql` must not change.
   (`scripts/Update-SchemaScript.ps1 -Check` must stay green.)
10. **`AdminNavigation` keeps working.** It reflects over subclasses of `AdminControllerBase`
    carrying `[AdminNav]`. New API controllers **must not** inherit `AdminControllerBase`.

---

## 5. Phase 1 — Mediation kernel

### 5.1 CREATE `src/LumaBeauty.Application/Common/Mediation/IRequest.cs`

```csharp
namespace LumaBeauty.Application.Common.Mediation;

/// <summary>Marker for a use-case request. Never implemented directly — use <see cref="IRequest{TResponse}"/>.</summary>
public interface IRequest;

/// <summary>A use case that answers with <typeparamref name="TResponse"/>.</summary>
public interface IRequest<out TResponse> : IRequest;
```

### 5.2 CREATE `src/LumaBeauty.Application/Common/Mediation/IRequestHandler.cs`

```csharp
namespace LumaBeauty.Application.Common.Mediation;

/// <summary>The single implementation of one use case.</summary>
public interface IRequestHandler<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    Task<TResponse> Handle(TRequest request, CancellationToken cancellationToken);
}
```

**DO NOT** give `cancellationToken` a default value. A default makes it easy to forget to pass
the token, which is how the reference lost cancellation.

### 5.3 CREATE `src/LumaBeauty.Application/Common/Mediation/IPipelineBehavior.cs`

```csharp
namespace LumaBeauty.Application.Common.Mediation;

/// <summary>Continues the pipeline: either the next behaviour or the handler itself.</summary>
public delegate Task<TResponse> RequestHandlerDelegate<TResponse>();

/// <summary>
/// Wraps every use case. Behaviours run outermost-first in registration order; each one decides
/// whether to call <paramref name="next"/>.
/// </summary>
public interface IPipelineBehavior<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken);
}
```

### 5.4 CREATE `src/LumaBeauty.Application/Common/Mediation/IMediator.cs`

```csharp
namespace LumaBeauty.Application.Common.Mediation;

/// <summary>
/// Sends a request to its one handler, through the behaviour pipeline. This is the only thing a
/// controller depends on.
/// </summary>
public interface IMediator
{
    Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken);
}
```

### 5.5 CREATE `src/LumaBeauty.Infrastructure/Mediation/Mediator.cs`

```csharp
using System.Collections.Concurrent;
using LumaBeauty.Application.Common.Mediation;
using Microsoft.Extensions.DependencyInjection;

namespace LumaBeauty.Infrastructure.Mediation;

/// <summary>
/// Resolves the handler for a request and runs it behind the registered behaviours.
/// <para>
/// The closed generic pair (request type, response type) is discovered once per request type and
/// cached, so a send costs one dictionary lookup, one service resolution and one virtual call —
/// no reflection and no <c>dynamic</c> on the hot path.
/// </para>
/// </summary>
public sealed class Mediator : IMediator
{
    private static readonly ConcurrentDictionary<Type, Invoker> Invokers = new();

    private readonly IServiceProvider _provider;

    public Mediator(IServiceProvider provider) => _provider = provider;

    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var invoker = (Invoker<TResponse>)Invokers.GetOrAdd(
            request.GetType(),
            static requestType => Create(requestType, typeof(TResponse)));

        return invoker.Invoke(_provider, request, cancellationToken);
    }

    private static Invoker Create(Type requestType, Type responseType) =>
        (Invoker)Activator.CreateInstance(
            typeof(TypedInvoker<,>).MakeGenericType(requestType, responseType))!;

    private abstract class Invoker;

    private abstract class Invoker<TResponse> : Invoker
    {
        public abstract Task<TResponse> Invoke(
            IServiceProvider provider, IRequest<TResponse> request, CancellationToken cancellationToken);
    }

    private sealed class TypedInvoker<TRequest, TResponse> : Invoker<TResponse>
        where TRequest : IRequest<TResponse>
    {
        public override Task<TResponse> Invoke(
            IServiceProvider provider, IRequest<TResponse> request, CancellationToken cancellationToken)
        {
            var typed = (TRequest)request;
            var handler = provider.GetRequiredService<IRequestHandler<TRequest, TResponse>>();

            RequestHandlerDelegate<TResponse> next = () => handler.Handle(typed, cancellationToken);

            // Registration order is outermost-first, so the chain is built back to front.
            var behaviors = provider.GetServices<IPipelineBehavior<TRequest, TResponse>>().ToArray();
            for (var index = behaviors.Length - 1; index >= 0; index--)
            {
                var behavior = behaviors[index];
                var pending = next;
                next = () => behavior.Handle(typed, pending, cancellationToken);
            }

            return next();
        }
    }
}
```

### 5.6 EDIT `src/LumaBeauty.Infrastructure/DependencyInjection.cs`

Replace the whole `RegisterHandlers` method:

```csharp
    /// <summary>
    /// Every public class in the Application layer whose name ends in "Handler" is one use case, registered (scoped)
    /// as itself. A new use case needs no registration line.
    /// </summary>
    private static void RegisterHandlers(IServiceCollection services)
    {
        foreach (var type in typeof(IUnitOfWork).Assembly.GetExportedTypes())
        {
            if (type is { IsClass: true, IsAbstract: false } && type.Name.EndsWith("Handler", StringComparison.Ordinal))
            {
                services.AddScoped(type);
            }
        }
    }
```

with:

```csharp
    /// <summary>
    /// Every public Application class that implements <see cref="IRequestHandler{TRequest,TResponse}"/> is one use
    /// case, registered (scoped) against that closed interface. A new use case needs no registration line: the
    /// mediator finds it by its request type.
    /// </summary>
    private static void RegisterHandlers(IServiceCollection services)
    {
        services.AddScoped<IMediator, Mediator>();

        foreach (var type in typeof(IUnitOfWork).Assembly.GetExportedTypes())
        {
            if (type is not { IsClass: true, IsAbstract: false })
            {
                continue;
            }

            foreach (var contract in type.GetInterfaces())
            {
                if (contract.IsGenericType
                    && contract.GetGenericTypeDefinition() == typeof(IRequestHandler<,>))
                {
                    services.AddScoped(contract, type);
                }
            }
        }

        // The only behaviour. Registration order is pipeline order.
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
    }
```

Add to the usings at the top of the file:

```csharp
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Common.Validation;
using LumaBeauty.Infrastructure.Mediation;
```

**DO NOT** keep the old `services.AddScoped(type)` self-registration. Leaving it lets a
controller keep injecting a handler class directly, which is exactly what this refactor removes.
Phase 7 adds an architecture test that fails if one does.

`ValidationBehavior` does not exist yet — Phase 2 creates it. The build is **expected to fail**
between step 5.6 and step 6.3. That is fine; do not stop.

### 5.7 GATE

```bash
dotnet build src/LumaBeauty.Application/LumaBeauty.Application.csproj -c Debug
```

Must succeed. (The Infrastructure project will not build until Phase 2 is done.)

---

## 6. Phase 2 — Validation

### 6.1 EDIT `Directory.Packages.props`

Add inside the existing `<ItemGroup>`:

```xml
    <PackageVersion Include="FluentValidation" Version="12.1.1" />
    <PackageVersion Include="FluentValidation.DependencyInjectionExtensions" Version="12.1.1" />
```

### 6.2 EDIT the two `.csproj` files

`src/LumaBeauty.Application/LumaBeauty.Application.csproj` — add before the existing `ProjectReference` group:

```xml
  <ItemGroup>
    <PackageReference Include="FluentValidation" />
  </ItemGroup>
```

`src/LumaBeauty.Infrastructure/LumaBeauty.Infrastructure.csproj` — add to the existing
`PackageReference` group:

```xml
    <PackageReference Include="FluentValidation.DependencyInjectionExtensions" />
```

> `FluentValidation` has no EF Core and no ASP.NET dependency, so invariant 3 holds.
> **Verify** after the build: `ArchitectureTests.Application_does_not_depend_on_infrastructure` must stay green.

### 6.3 CREATE `src/LumaBeauty.Application/Common/Validation/ResultFailure.cs`

```csharp
using System.Reflection;

namespace LumaBeauty.Application.Common.Validation;

/// <summary>
/// Builds a failed <see cref="Result"/> of the response type a use case declares, so a behaviour can refuse a
/// request without knowing which concrete result it answers with. The factory is resolved once per closed
/// response type by the static constructor and then costs one delegate call.
/// </summary>
/// <remarks>
/// <see langword="null"/> when the response type is neither <see cref="Result"/> nor <c>Result&lt;T&gt;</c> —
/// such a use case cannot report a validation failure as a value and must not have a validator.
/// </remarks>
internal static class ResultFailure<TResponse>
{
    public static readonly Func<AppError, TResponse>? Create = Build();

    private static Func<AppError, TResponse>? Build()
    {
        var type = typeof(TResponse);

        if (type == typeof(Result))
        {
            return static error => (TResponse)(object)Result.Fail(error);
        }

        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(Result<>))
        {
            return null;
        }

        // DeclaredOnly matters: Result<T>.Fail hides Result.Fail with the same signature, and without it
        // reflection sees both and throws AmbiguousMatchException.
        var fail = type.GetMethod(
            nameof(Result.Fail),
            BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly,
            binder: null,
            types: [typeof(AppError)],
            modifiers: null);

        return fail?.CreateDelegate<Func<AppError, TResponse>>();
    }
}
```

### 6.4 CREATE `src/LumaBeauty.Application/Common/Validation/ValidationBehavior.cs`

```csharp
using FluentValidation;
using FluentValidation.Results;
using LumaBeauty.Application.Common.Mediation;

namespace LumaBeauty.Application.Common.Validation;

/// <summary>
/// Runs every validator registered for a request before its handler. A request that fails is refused as a
/// <em>value</em> — <c>Result.Fail(AppError.Validation(...))</c> — never as an exception, because the field
/// messages have to reach a Razor form's ModelState and the storefront's problem-details <c>errors</c> object.
/// A request with no validator costs one empty-array check.
/// </summary>
public sealed class ValidationBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IValidator<TRequest>[] _validators;

    public ValidationBehavior(IEnumerable<IValidator<TRequest>> validators) => _validators = validators.ToArray();

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        if (_validators.Length == 0)
        {
            return await next();
        }

        List<ValidationFailure>? failures = null;
        foreach (var validator in _validators)
        {
            var result = await validator.ValidateAsync(request, cancellationToken);
            if (result.IsValid)
            {
                continue;
            }

            failures ??= [];
            failures.AddRange(result.Errors);
        }

        if (failures is null)
        {
            return await next();
        }

        var fields = failures
            .GroupBy(failure => ToCamelCase(failure.PropertyName))
            .ToDictionary(
                group => group.Key,
                group => group.Select(failure => failure.ErrorMessage).Distinct().ToArray());

        var fail = ResultFailure<TResponse>.Create
            ?? throw new InvalidOperationException(
                $"{typeof(TRequest).Name} has a validator, but its answer {typeof(TResponse).Name} is neither "
                + "Result nor Result<T>, so the failure has nowhere to go. Either drop the validator or make the "
                + "use case answer with a Result.");

        return fail(AppError.Validation(fields, "Please correct the highlighted fields"));
    }

    /// <summary>
    /// Field names reach the browser as the JSON property names the storefront and the admin forms use.
    /// A nested path keeps its dots: "Lines[0].Quantity" becomes "lines[0].quantity".
    /// </summary>
    private static string ToCamelCase(string propertyName)
    {
        if (string.IsNullOrEmpty(propertyName))
        {
            return propertyName;
        }

        return string.Join('.', propertyName.Split('.').Select(LowerFirst));

        static string LowerFirst(string segment) =>
            segment.Length == 0 || char.IsLower(segment[0])
                ? segment
                : char.ToLowerInvariant(segment[0]) + segment[1..];
    }
}
```

### 6.5 EDIT `src/LumaBeauty.Infrastructure/DependencyInjection.cs` — register validators

Inside `AddLumaBeautyInfrastructure`, immediately **before** the existing `RegisterHandlers(services);`
line, add:

```csharp
        services.AddValidatorsFromAssembly(typeof(IUnitOfWork).Assembly, includeInternalTypes: false);
```

and add the using:

```csharp
using FluentValidation;
```

### 6.6 Where validators live and how they are named

```
src/LumaBeauty.Application/<Area>/Validators/<UseCase>Validator.cs
```

Examples:

```
Application/Administration/Validators/CreateBrandCommandValidator.cs
Application/Administration/Validators/UpdateBrandCommandValidator.cs
Application/Catalog/Validators/GetProductsQueryValidator.cs
Application/Checkout/Validators/PlaceOrderCommandValidator.cs
```

Rules:

- A validator validates **the request record**, never a DTO nested inside it:
  `AbstractValidator<CreateBrandCommand>`, not `AbstractValidator<BrandWriteDto>`.
- `public sealed class`. `AddValidatorsFromAssembly` is called with `includeInternalTypes: false`.
- Messages are the **user-facing sentence** (LumaBeauty surfaces messages, not codes —
  unlike KACCC, which surfaces `WithErrorCode`). Match the wording already in
  `Application/Common/AddressValidator.cs` and the `*Rules.Check` methods.
- Property names must match the **form field / JSON property** the client sends, because
  `ValidationBehavior` camel-cases them straight into `AppError.Fields`.
  Use `.OverridePropertyName("name")` when the record property and the wire name differ.
- Database lookups are allowed via `MustAsync` with an injected read-query interface — exactly as
  the reference's `CreateOrUpdateBookValidator` injects `IBookReadStore`. The validator is
  constructor-injected by DI, so **do not** `new` it inside a handler.

### 6.7 Worked example — CREATE `src/LumaBeauty.Application/Administration/Validators/CreateBrandCommandValidator.cs`

```csharp
using FluentValidation;

namespace LumaBeauty.Application.Administration.Validators;

/// <summary>
/// The shape rules for a new brand. Uniqueness is not checked here: the database decides that, and
/// <see cref="CreateBrandCommandHandler"/> turns a refusal into the "name already exists" answer without a
/// race between the check and the insert.
/// </summary>
public sealed class CreateBrandCommandValidator : AbstractValidator<CreateBrandCommand>
{
    public CreateBrandCommandValidator()
    {
        RuleFor(command => command.Input.Name)
            .NotEmpty().WithMessage("A name is required.")
            .MaximumLength(BrandRules.NameMaxLength)
                .WithMessage($"The name cannot be longer than {BrandRules.NameMaxLength} characters.")
            .OverridePropertyName("name");

        RuleFor(command => command.Input.Origin)
            .MaximumLength(BrandRules.OriginMaxLength)
                .WithMessage($"The origin cannot be longer than {BrandRules.OriginMaxLength} characters.")
            .OverridePropertyName("origin");

        RuleFor(command => command.Input.LogoUrl)
            .MaximumLength(BrandRules.LogoUrlMaxLength)
                .WithMessage($"The logo address cannot be longer than {BrandRules.LogoUrlMaxLength} characters.")
            .OverridePropertyName("logoUrl");
    }
}
```

`BrandRules` is currently `internal static` in `Administration/BrandAdminHandlers.cs:6`.
Change it to `public static class BrandRules` so the validator can read the limits. **DO NOT**
duplicate the numbers.

### 6.8 Validator migration rule for existing inline checks

Several handlers validate inline today (`BrandRules.Check`, `ReferenceDataRules`,
`AddressValidator.Validate`, the paging/sort checks in `GetProductsQueryHandler`).

**The rule:** move a check into a FluentValidation validator **only when it is a pure
shape/range check on the request**. Leave it in the handler when it

- needs an entity already loaded for the write (e.g. "cannot change a paid book to free once sold"), or
- is the interpretation of a database refusal (`TryAddAsync` returned `false`), or
- is a cross-aggregate invariant checked inside the transaction.

After moving a check, **delete the inline copy**. Two copies of a rule is how they diverge.

For `BrandRules` concretely — its current signature is

```csharp
// Administration/BrandAdminHandlers.cs:16
public static (string Name, string Origin, string? LogoUrl, Dictionary<string, string[]> Errors) Check(BrandWriteDto input)
```

Split it into **two** members and delete `Check`:

```csharp
/// <summary>The tidied values to store: trimmed, white-space collapsed, empty strings turned into null.</summary>
public static (string Name, string Origin, string? LogoUrl) Normalize(BrandWriteDto input) { /* the tidying half of Check */ }

public const int IdMaxLength = 64;      // unchanged — the validator reads these
public const int NameMaxLength = 200;
public const int OriginMaxLength = 120;
public const int LogoUrlMaxLength = 500;
```

The `Dictionary<string, string[]> Errors` half becomes `CreateBrandCommandValidator` /
`UpdateBrandCommandValidator` (§6.7). **The validator must produce the same field keys
(`name`, `origin`, `logoUrl`) and the same messages**, because `AdminBrandPageTests` asserts the
rendered text under each input.

`CategoryRules`, `BannerRules` and `ReferenceDataRules` follow the same split. `BannerRules`
(`Administration/BannerRules.cs:110`) performs an **async category lookup** — that rule moves into
the validator as `MustAsync` with `IProductReadQueries` injected, not into `Normalize`.

### 6.9 GATE

```bash
dotnet build -c Debug
```

Whole solution must build.

---

## 7. Phase 3 — Convert the 79 handlers

### 7.1 The mechanical recipe

For each handler, in its existing file:

**Step A — write the request record directly above the handler class.**

```csharp
public sealed record <Name>Command(<parameters of HandleAsync, minus CancellationToken>)
    : IRequest<<return type of HandleAsync, unwrapped from Task<>>>;
```

Naming: `<Name>CommandHandler` → `<Name>Command`; `<Name>QueryHandler` → `<Name>Query`.

**Step B — add the interface to the handler class.**

```csharp
public sealed class CreateBrandCommandHandler
    : IRequestHandler<CreateBrandCommand, Result<BrandDto>>
```

**Step C — change the method signature.**

```csharp
// before
public async Task<Result<BrandDto>> HandleAsync(BrandWriteDto input, CancellationToken cancellationToken = default)

// after
public async Task<Result<BrandDto>> Handle(CreateBrandCommand command, CancellationToken cancellationToken)
```

**Step D — destructure the record on the first line of the body**, so the rest of the method is
untouched:

```csharp
{
    var input = command.Input;
    // ... every existing line below is unchanged ...
}
```

For a single-parameter handler this is one line. For a multi-parameter handler:

```csharp
{
    var (id, input) = command;      // positional records support deconstruction
    // ...
}
```

**DO NOT** rewrite handler bodies in this phase. The only edits are the signature and the
destructuring line. Behaviour changes and validator extraction belong to Phase 2 / Phase 6.

**Step E — add the using** to the top of the file:

```csharp
using LumaBeauty.Application.Common.Mediation;
```

### 7.2 Worked example — `Application/Administration/BrandAdminHandlers.cs`

Before (lines 89-137, abbreviated):

```csharp
public sealed class CreateBrandCommandHandler
{
    private readonly IBrandRepository _brands;

    public CreateBrandCommandHandler(IBrandRepository brands) => _brands = brands;

    public async Task<Result<BrandDto>> HandleAsync(BrandWriteDto input, CancellationToken cancellationToken = default)
    {
        var (name, origin, logoUrl, errors) = BrandRules.Check(input);
        if (errors.Count > 0)
        {
            return Result<BrandDto>.Fail(AppError.Validation(errors, "Please correct the highlighted fields"));
        }
        // ... unchanged ...
    }
}
```

After:

```csharp
public sealed record CreateBrandCommand(BrandWriteDto Input) : IRequest<Result<BrandDto>>;

public sealed class CreateBrandCommandHandler
    : IRequestHandler<CreateBrandCommand, Result<BrandDto>>
{
    private readonly IBrandRepository _brands;

    public CreateBrandCommandHandler(IBrandRepository brands) => _brands = brands;

    public async Task<Result<BrandDto>> Handle(CreateBrandCommand command, CancellationToken cancellationToken)
    {
        var input = command.Input;

        var (name, origin, logoUrl) = BrandRules.Normalize(input);   // ← the error half moved to the validator (§6.8)
        // ... everything else unchanged ...
    }
}
```

And for the two-parameter update:

```csharp
public sealed record UpdateBrandCommand(string Id, BrandWriteDto Input) : IRequest<Result<BrandDto>>;

public sealed class UpdateBrandCommandHandler
    : IRequestHandler<UpdateBrandCommand, Result<BrandDto>>
{
    public async Task<Result<BrandDto>> Handle(UpdateBrandCommand command, CancellationToken cancellationToken)
    {
        var (id, input) = command;
        // ... unchanged ...
    }
}
```

A parameterless query:

```csharp
public sealed record GetBrandsAdminQuery : IRequest<IReadOnlyList<BrandAdminDto>>;

public sealed class GetBrandsAdminQueryHandler
    : IRequestHandler<GetBrandsAdminQuery, IReadOnlyList<BrandAdminDto>>
{
    private readonly IBrandAdminReadQueries _reads;

    public GetBrandsAdminQueryHandler(IBrandAdminReadQueries reads) => _reads = reads;

    public Task<IReadOnlyList<BrandAdminDto>> Handle(GetBrandsAdminQuery query, CancellationToken cancellationToken) =>
        _reads.GetBrandsAsync(cancellationToken);
}
```

> A parameterless record still needs an instance at the call site: `new GetBrandsAdminQuery()`.
> **DO NOT** use a `record struct` — the mediator caches by `request.GetType()` and a struct would box.

### 7.3 The three handler-to-handler dependencies (§2.4) — convert to `IMediator`

This is the reference pattern (`CreateBookHandler` injects `IMediator`).

**`Auth/AuthHandlers.cs` — `AdminLoginCommandHandler`:**

```csharp
// before
private readonly LoginCommandHandler _login;
public AdminLoginCommandHandler(LoginCommandHandler login, IAccountService accounts) { ... }
var result = await _login.HandleAsync(email, password, cancellationToken);

// after
private readonly IMediator _mediator;
public AdminLoginCommandHandler(IMediator mediator, IAccountService accounts) { ... }
var result = await _mediator.Send(new LoginCommand(email, password), cancellationToken);
```

Apply the same change to:

- `Administration/AdminOrderEntryHandlers.cs` → `PreviewAdminOrderQueryHandler` (`QuoteCheckoutQueryHandler` → `QuoteCheckoutQuery`)
- `Administration/ReportExport.cs` → `ExportReportQueryHandler` (four report query handlers → four query records)

### 7.4 Full conversion table (79 handler classes → 81 use cases)

Response type = the `T` in the current `Task<T>`.

> The count differs because `GetReferenceDataQueryHandler` is not a use case — it is a
> three-method facade (§7.4.1). It becomes three.

#### `Auth/AuthHandlers.cs`

| Handler | Request record | Response |
|---|---|---|
| `RegisterCustomerCommandHandler` | `RegisterCustomerCommand` | `Result<string>` |
| `LoginCommandHandler` | `LoginCommand` | `Result<string>` |
| `AdminLoginCommandHandler` | `AdminLoginCommand` | `Result<string>` |
| `GetCurrentUserQueryHandler` | `GetCurrentUserQuery(string UserId)` | `Result<UserDto>` |

#### `Auth/PasswordResetHandlers.cs`

| Handler | Request record | Response |
|---|---|---|
| `RequestPasswordResetCommandHandler` | `RequestPasswordResetCommand` | `Result` |
| `ResetPasswordCommandHandler` | `ResetPasswordCommand` | `Result` |

#### `Catalog/CatalogQueryHandlers.cs`

| Handler | Request record | Response |
|---|---|---|
| `GetProductsQueryHandler` | `GetProductsQuery(ProductSearchRequest Request)` | `Result<PagedProductsDto>` |
| `GetProductDetailsQueryHandler` | `GetProductDetailsQuery(string Id)` | `Result<ProductDto>` |
| `GetReferenceDataQueryHandler` | **split — see §7.4.1** | — |

#### 7.4.1 `GetReferenceDataQueryHandler` must be split

It is the one class in the layer that is not a single use case:

```csharp
public sealed class GetReferenceDataQueryHandler          // Catalog/CatalogQueryHandlers.cs:51
{
    public Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(CancellationToken ct = default);
    public Task<IReadOnlyList<BrandDto>>    GetBrandsAsync(CancellationToken ct = default);
    public Task<IReadOnlyList<BannerDto>>   GetBannersAsync(bool activeOnly, CancellationToken ct = default);
}
```

**DELETE the class** and replace it with three use cases in the same file:

```csharp
public sealed record GetCategoriesQuery : IRequest<IReadOnlyList<CategoryDto>>;

public sealed class GetCategoriesQueryHandler : IRequestHandler<GetCategoriesQuery, IReadOnlyList<CategoryDto>>
{
    private readonly IProductReadQueries _queries;

    public GetCategoriesQueryHandler(IProductReadQueries queries) => _queries = queries;

    public Task<IReadOnlyList<CategoryDto>> Handle(GetCategoriesQuery query, CancellationToken cancellationToken) =>
        _queries.GetCategoriesAsync(cancellationToken);
}

public sealed record GetBrandsQuery : IRequest<IReadOnlyList<BrandDto>>;

public sealed class GetBrandsQueryHandler : IRequestHandler<GetBrandsQuery, IReadOnlyList<BrandDto>>
{
    private readonly IProductReadQueries _queries;

    public GetBrandsQueryHandler(IProductReadQueries queries) => _queries = queries;

    public Task<IReadOnlyList<BrandDto>> Handle(GetBrandsQuery query, CancellationToken cancellationToken) =>
        _queries.GetBrandsAsync(cancellationToken);
}

/// <param name="ActiveOnly">The storefront asks for the live banners; the administration pages ask for all of them.</param>
public sealed record GetBannersQuery(bool ActiveOnly) : IRequest<IReadOnlyList<BannerDto>>;

public sealed class GetBannersQueryHandler : IRequestHandler<GetBannersQuery, IReadOnlyList<BannerDto>>
{
    private readonly IProductReadQueries _queries;

    public GetBannersQueryHandler(IProductReadQueries queries) => _queries = queries;

    public Task<IReadOnlyList<BannerDto>> Handle(GetBannersQuery query, CancellationToken cancellationToken) =>
        _queries.GetBannersAsync(query.ActiveOnly, cancellationToken);
}
```

Its seven call sites, all of which become `_mediator.Send(...)`:

| File | Line | Call | Becomes |
|---|---|---|---|
| `Endpoints/CatalogEndpoints.cs` | 86 | `GetCategoriesAsync(ct)` | `new GetCategoriesQuery()` |
| `Endpoints/CatalogEndpoints.cs` | 94 | `GetBrandsAsync(ct)` | `new GetBrandsQuery()` |
| `Endpoints/CatalogEndpoints.cs` | 102 | `GetBannersAsync(activeOnly: true, ct)` | `new GetBannersQuery(ActiveOnly: true)` |
| `Endpoints/AdminEndpoints.cs` | 237 | `GetBannersAsync(activeOnly: false, ct)` | `new GetBannersQuery(ActiveOnly: false)` |
| `Areas/Admin/Controllers/BannersController.cs` | 57, 58, 243 | banners + categories | `GetBannersQuery(false)`, `GetCategoriesQuery()` |
| `Areas/Admin/Controllers/ProductsController.cs` | 78, 79, 311, 312 | categories + brands | `GetCategoriesQuery()`, `GetBrandsQuery()` |

**DO NOT** leave the facade in place "for compatibility". Two ways to read the same list is how
the admin banner page and the storefront banner list drift apart.

#### `Checkout/`

| Handler | File | Request record | Response |
|---|---|---|---|
| `GetOrderQueryHandler` | `OrderQueryHandlers.cs` | `GetOrderQuery` | `Result<OrderDto>` |
| `GetCheckoutAttemptQueryHandler` | `OrderQueryHandlers.cs` | `GetCheckoutAttemptQuery` | `Result<PlaceOrderResponse>` |
| `GetCustomerOrdersQueryHandler` | `OrderQueryHandlers.cs` | `GetCustomerOrdersQuery` | `Result<PagedOrdersDto>` |
| `PlaceOrderCommandHandler` | `PlaceOrderCommandHandler.cs` | `PlaceOrderCommand` | `Result<PlaceOrderResponse>` |
| `QuoteCheckoutQueryHandler` | `QuoteCheckoutQueryHandler.cs` | `QuoteCheckoutQuery` | `Result<CheckoutQuoteResponse>` |

> `PlaceOrderCommandHandler` is the largest (21 KB) and drives `ITransactionRunner`.
> Convert the signature only. **DO NOT** touch its transaction logic.

#### `Customers/CustomerHandlers.cs`

| Handler | Request record | Response |
|---|---|---|
| `GetAddressesQueryHandler` | `GetAddressesQuery` | `IReadOnlyList<AddressDto>` |
| `AddAddressCommandHandler` | `AddAddressCommand` | `Result<IReadOnlyList<AddressDto>>` |
| `DeleteAddressCommandHandler` | `DeleteAddressCommand` | `Result<IReadOnlyList<AddressDto>>` |
| `GetWishlistQueryHandler` | `GetWishlistQuery(string UserId)` | `IReadOnlyList<string>` |
| `AddWishlistCommandHandler` | `AddWishlistCommand` | `Result<Unit>` |
| `RemoveWishlistCommandHandler` | `RemoveWishlistCommand` | `Result<Unit>` |

#### `Orders/`

| Handler | File | Request record | Response |
|---|---|---|---|
| `GetAdminOrderQueryHandler` | `AdminOrderViewHandlers.cs` | `GetAdminOrderQuery` | `Result<AdminOrderViewDto>` |
| `CancelOrderCommandHandler` | `OrderLifecycleHandlers.cs` | `CancelOrderCommand` | `Result<OrderDto>` |
| `ChangeOrderStatusCommandHandler` | `OrderLifecycleHandlers.cs` | `ChangeOrderStatusCommand` | `Result<OrderDto>` |
| `CollectPaymentCommandHandler` | `OrderLifecycleHandlers.cs` | `CollectPaymentCommand` | `Result<OrderDto>` |
| `GetAdminOrdersQueryHandler` | `OrderLifecycleHandlers.cs` | `GetAdminOrdersQuery(AdminOrderSearchRequest Request)` | `Result<PagedOrdersDto>` |
| `GetAdminMetricsQueryHandler` | `OrderLifecycleHandlers.cs` | `GetAdminMetricsQuery` | `AdminMetricsDto` |

#### `Administration/BannerAdminHandlers.cs`

| Handler | Request record | Response |
|---|---|---|
| `GetBannerQueryHandler` | `GetBannerQuery(string Id)` | `Result<BannerDto>` |
| `CreateBannerCommandHandler` | `CreateBannerCommand` | `Result<BannerDto>` |
| `UpdateBannerCommandHandler` | `UpdateBannerCommand` | `Result<BannerDto>` |
| `DeleteBannerCommandHandler` | `DeleteBannerCommand(string Id)` | `Result<BannerDto>` |
| `MoveBannerCommandHandler` | `MoveBannerCommand` | `Result<BannerMoveResult>` |
| `SetBannerActiveCommandHandler` | `SetBannerActiveCommand` | `Result<BannerDto>` |

#### `Administration/BrandAdminHandlers.cs`

| Handler | Request record | Response |
|---|---|---|
| `GetBrandsAdminQueryHandler` | `GetBrandsAdminQuery` | `IReadOnlyList<BrandAdminDto>` |
| `GetBrandAdminQueryHandler` | `GetBrandAdminQuery(string Id)` | `Result<BrandAdminDto>` |
| `CreateBrandCommandHandler` | `CreateBrandCommand(BrandWriteDto Input)` | `Result<BrandDto>` |
| `UpdateBrandCommandHandler` | `UpdateBrandCommand(string Id, BrandWriteDto Input)` | `Result<BrandDto>` |
| `DeleteBrandCommandHandler` | `DeleteBrandCommand(string Id)` | `Result<BrandDto>` |

#### `Administration/CategoryAdminHandlers.cs`

| Handler | Request record | Response |
|---|---|---|
| `GetCategoriesAdminQueryHandler` | `GetCategoriesAdminQuery` | `IReadOnlyList<CategoryAdminDto>` |
| `GetCategoryAdminQueryHandler` | `GetCategoryAdminQuery(string Id)` | `Result<CategoryAdminDto>` |
| `CreateCategoryCommandHandler` | `CreateCategoryCommand` | `Result<CategoryDto>` |
| `UpdateCategoryCommandHandler` | `UpdateCategoryCommand` | `Result<CategoryDto>` |
| `DeleteCategoryCommandHandler` | `DeleteCategoryCommand(string Id)` | `Result<CategoryAdminDto>` |

#### `Administration/CompetitorHandlers.cs`

| Handler | Request record | Response |
|---|---|---|
| `GetCompetitorLinksQueryHandler` | `GetCompetitorLinksQuery` | `PagedCompetitorsDto` |
| `GetCompetitorTargetsQueryHandler` | `GetCompetitorTargetsQuery` | `IReadOnlyList<CompetitorTargetDto>` |
| `SetCompetitorLinkCommandHandler` | `SetCompetitorLinkCommand` | `Result<CompetitorLinkSavedDto>` |
| `ScrapeCompetitorPriceCommandHandler` | `ScrapeCompetitorPriceCommand` | `Result<CompetitorScrapeDto>` |
| `ApplyCompetitorPriceCommandHandler` | `ApplyCompetitorPriceCommand` | `Result<CompetitorAppliedDto>` |
| `ApplyAllCompetitorPricesCommandHandler` | `ApplyAllCompetitorPricesCommand` | `Result<CompetitorBulkApplyDto>` |
| `GetCompetitorHistoryQueryHandler` | `GetCompetitorHistoryQuery` | `Result<CompetitorHistoryDto>` |

#### `Administration/CustomerAdminHandlers.cs`

| Handler | Request record | Response |
|---|---|---|
| `ListCustomersQueryHandler` | `ListCustomersQuery` | `PagedCustomersDto` |
| `GetCustomerDetailsQueryHandler` | `GetCustomerDetailsQuery` | `Result<CustomerDetailsDto>` |
| `BlockCustomerCommandHandler` | `BlockCustomerCommand(string CustomerId)` | `Result<CustomerIdentityDto>` |
| `UnblockCustomerCommandHandler` | `UnblockCustomerCommand(string CustomerId)` | `Result<CustomerIdentityDto>` |

#### `Administration/DiscountAdminHandlers.cs` + `PromotionAdminHandlers.cs`

| Handler | Request record | Response |
|---|---|---|
| `GetDiscountDetailsQueryHandler` | `GetDiscountDetailsQuery` | `Result<DiscountDetailsDto>` |
| `UpdateDiscountCommandHandler` | `UpdateDiscountCommand` | `Result<DiscountDto>` |
| `SetDiscountActiveCommandHandler` | `SetDiscountActiveCommand` | `Result<DiscountDto>` |
| `GetDiscountsQueryHandler` | `GetDiscountsQuery` | `IReadOnlyList<DiscountDto>` |
| `CreateDiscountCommandHandler` | `CreateDiscountCommand` | `Result<DiscountDto>` |
| `ArchiveDiscountCommandHandler` | `ArchiveDiscountCommand` | `Result<DiscountDto>` |
| `SaveBannersCommandHandler` | `SaveBannersCommand` | `Result<IReadOnlyList<BannerDto>>` |
| `UploadImageCommandHandler` | `UploadImageCommand(Stream Content, string ContentType)` | `Result<ImageUploadResult>` |

#### `Administration/ProductAdminHandlers.cs` + `RestoreProductCommandHandler.cs` + `InventoryAdminHandler.cs`

| Handler | Request record | Response |
|---|---|---|
| `GetAdminProductsQueryHandler` | `GetAdminProductsQuery` | `Result<PagedProductsDto>` |
| `CreateProductCommandHandler` | `CreateProductCommand` | `Result<ProductDto>` |
| `UpdateProductCommandHandler` | `UpdateProductCommand` | `Result<ProductDto>` |
| `ArchiveProductCommandHandler` | `ArchiveProductCommand(string ProductId)` | `Result<ProductDto>` |
| `RestoreProductCommandHandler` | `RestoreProductCommand(string ProductId)` | `Result<ProductDto>` |
| `AdjustInventoryCommandHandler` | `AdjustInventoryCommand` | `Result<ProductDto>` |

#### `Administration/ReportHandlers.cs` + `ReportExport.cs`

| Handler | Request record | Response |
|---|---|---|
| `GetSalesReportQueryHandler` | `GetSalesReportQuery` | `Result<SalesReportDto>` |
| `GetProductSalesReportQueryHandler` | `GetProductSalesReportQuery` | `Result<ProductSalesReportDto>` |
| `GetCouponReportQueryHandler` | `GetCouponReportQuery` | `Result<CouponReportDto>` |
| `GetStockReportQueryHandler` | `GetStockReportQuery` | `Result<StockReportDto>` |
| `GetReportFilterOptionsQueryHandler` | `GetReportFilterOptionsQuery` | `ReportFilterOptions` |
| `ExportReportQueryHandler` | `ExportReportQuery` | `Result<ReportFileDto>` |

#### `Administration/StockAdminHandlers.cs` + `StockLedgerHandlers.cs`

| Handler | Request record | Response |
|---|---|---|
| `GetStockListQueryHandler` | `GetStockListQuery(StockListRequest Request)` | `PagedStockDto` |
| `GetStockVariantQueryHandler` | `GetStockVariantQuery` | `Result<StockVariantDto>` |
| `GetStockLedgerQueryHandler` | `GetStockLedgerQuery` | `PagedStockLedgerDto` |

#### `Administration/AdminOrderEntryHandlers.cs` + `OrderEntryLookupHandlers.cs`

| Handler | Request record | Response |
|---|---|---|
| `PreviewAdminOrderQueryHandler` | `PreviewAdminOrderQuery` | `Result<CheckoutQuoteDto>` |
| `PlaceAdminOrderCommandHandler` | `PlaceAdminOrderCommand` | `Result<AdminOrderEntryResult>` |
| `SearchOrderEntryVariantsQueryHandler` | `SearchOrderEntryVariantsQuery` | `IReadOnlyList<OrderEntryVariantDto>` |

### 7.5 GATE

```bash
dotnet build -c Debug
```

This will report errors in `Api/Endpoints/*.cs` and `Api/Areas/Admin/Controllers/*.cs` because
`HandleAsync` no longer exists. **That is the expected state.** Phases 4 and 5 fix them.
Confirm there are **no errors inside `src/LumaBeauty.Application`** before continuing:

```bash
dotnet build src/LumaBeauty.Application/LumaBeauty.Application.csproj -c Debug
dotnet build src/LumaBeauty.Infrastructure/LumaBeauty.Infrastructure.csproj -c Debug
```

Both must succeed.

---

## 8. Phase 4 — Admin MVC controllers

### 8.1 The rule

Every controller under `src/LumaBeauty.Api/Areas/Admin/Controllers/` replaces **all** injected
handler fields with **one** `IMediator`.

**DO NOT** change:

- `[AdminNav(...)]` attributes — `AdminNavigation` reflects over them to build the menu.
- the base class `AdminControllerBase` — it carries `[Area]`, `[Authorize(Policy = "Admin")]`
  and `[ApiExplorerSettings(IgnoreApi = true)]`.
- any `View(...)`, `RedirectToAction(...)`, `Flash(...)`, `ModelState` call.
- action names or HTTP verb attributes. The admin routes are
  `admin/{controller}/{action}/{id?}` — a renamed action is a dead link.

### 8.2 Worked example — `Areas/Admin/Controllers/BrandsController.cs`

> The `StoreLogoAsync` half of this example is **superseded by §14**: a form no longer carries a file, so the
> controller has no upload step and the model has no `LogoFile`. The mediator and `ModelState` shape below is what
> the tree looks like.

```csharp
using LumaBeauty.Api.Areas.Admin.Infrastructure;
using LumaBeauty.Api.Areas.Admin.Models.Brands;
using LumaBeauty.Application.Administration;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Areas.Admin.Controllers;

/// <summary>
/// Product brands: the list with how many products each carries, the create and edit form (name, origin, logo), and
/// delete, which only works for a brand no product uses. The storefront's brand list reads the same rows, so a change
/// here shows there at once.
/// </summary>
[AdminNav("Brands", "award", 110, Group = "Catalog")]
public sealed class BrandsController : AdminControllerBase
{
    private readonly IMediator _mediator;

    public BrandsController(IMediator mediator) => _mediator = mediator;

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        View(new BrandIndexModel(await _mediator.Send(new GetBrandsAdminQuery(), cancellationToken)));

    [HttpGet]
    public IActionResult Create() => View(new BrandFormModel());

    [HttpPost]
    public async Task<IActionResult> Create(BrandFormModel form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid && await StoreLogoAsync(form, cancellationToken))
        {
            var result = await _mediator.Send(new CreateBrandCommand(form.ToWriteDto()), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Brand {result.Value!.Name} created.");
                return RedirectToAction(nameof(Index));
            }

            ModelState.AddAppError(result.Error!);
        }

        return View(form);
    }

    [HttpGet]
    public async Task<IActionResult> Edit(string id, CancellationToken cancellationToken) =>
        await EditPageAsync(id, form: null, cancellationToken);

    [HttpPost]
    public async Task<IActionResult> Edit(string id, BrandFormModel form, CancellationToken cancellationToken)
    {
        if (ModelState.IsValid && await StoreLogoAsync(form, cancellationToken))
        {
            var result = await _mediator.Send(new UpdateBrandCommand(id, form.ToWriteDto()), cancellationToken);
            if (result.IsSuccess)
            {
                Flash(FlashLevel.Success, $"Brand {result.Value!.Name} saved.");
                return RedirectToAction(nameof(Index));
            }

            if (result.Error!.Code == ErrorCodes.NotFound)
            {
                return NotFound();
            }

            ModelState.AddAppError(result.Error);
        }

        return await EditPageAsync(id, form, cancellationToken);
    }

    [HttpPost]
    public async Task<IActionResult> Delete(string id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new DeleteBrandCommand(id), cancellationToken);
        if (result.IsSuccess)
        {
            Flash(FlashLevel.Success, $"Brand {result.Value!.Name} deleted.");
        }
        else if (result.Error!.Code == ErrorCodes.NotFound)
        {
            return NotFound();
        }
        else
        {
            Flash(FlashLevel.Error, result.Error.Message);
        }

        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Uploads the chosen logo file and makes its address the form's logo address, so the form shows (and a retry
    /// keeps) the stored image rather than uploading it again. False, with the reason on the file field, when it was refused.
    /// </summary>
    private async Task<bool> StoreLogoAsync(BrandFormModel form, CancellationToken cancellationToken)
    {
        if (form.LogoFile is null)
        {
            return true;
        }

        await using var content = form.LogoFile.OpenReadStream();
        var uploaded = await _mediator.Send(
            new UploadImageCommand(content, form.LogoFile.ContentType), cancellationToken);

        if (!uploaded.IsSuccess)
        {
            ModelState.AddModelError(nameof(BrandFormModel.LogoFile), uploaded.Error!.Message);
            return false;
        }

        form.LogoUrl = uploaded.Value!.Url;
        form.LogoFile = null;
        ModelState.Remove(nameof(BrandFormModel.LogoUrl));
        return true;
    }

    private async Task<IActionResult> EditPageAsync(string id, BrandFormModel? form, CancellationToken cancellationToken)
    {
        var details = await _mediator.Send(new GetBrandAdminQuery(id), cancellationToken);
        if (!details.IsSuccess)
        {
            return NotFound();
        }

        return View("Edit", new BrandEditModel(form ?? BrandFormModel.From(details.Value!), details.Value!));
    }
}
```

Result: **6 fields and a 6-parameter constructor → 1 field and a 1-parameter constructor.**
Every action body is otherwise unchanged.

### 8.3 Controllers to convert — 12 classes in 13 files

`Areas/Admin/Controllers/` holds 15 files / 14 classes. Twelve of them inject handlers:

| File | Class | Handler fields today |
|---|---|---|
| `BannersController.cs` | `BannersController` | 8 |
| `BrandsController.cs` | `BrandsController` | 6 |
| `CategoriesController.cs` | `CategoriesController` | 6 |
| `CouponsController.cs` | `CouponsController` | several |
| `CustomersController.cs` | `CustomersController` | several |
| `DashboardController.cs` | `DashboardController` | 1 |
| `OrdersController.cs` + `OrdersController.Entry.cs` | `OrdersController` (**one partial class, two files**) | several |
| `ProductsController.cs` | `ProductsController` | **8 — the worst case** |
| `ReportsController.cs` | `ReportsController` | several |
| `ScraperController.cs` | `ScraperController` | several |
| `StockController.cs` | `StockController` | several |
| `AccountController.cs` | `AccountController` | 1 (`AdminLoginCommandHandler`) + `BrowserSession` |

`AccountController` is converted too, but **only its handler field**: `AdminLoginCommandHandler`
becomes `IMediator` + `new AdminLoginCommand(...)`. Its `BrowserSession` dependency, its
`[AllowAnonymous]` actions and its `[EnableRateLimiting("auth")]` on `Login` stay exactly as they are.

**Not converted:** `AdminControllerBase.cs` (the base itself) and `ErrorController.cs` (injects nothing).

`OrdersController.cs` and `OrdersController.Entry.cs` are **two halves of one partial class**.
Declare the `IMediator` field and the constructor in `OrdersController.cs` only;
`OrdersController.Entry.cs` uses the inherited field. **DO NOT** declare either twice — a partial
class with two constructors of the same arity does not compile, and that error will look like it
comes from the wrong file.

### 8.4 GATE

```bash
# MSBuild prints Windows paths with backslashes, so the pattern must not hard-code a slash.
dotnet build src/LumaBeauty.Api/LumaBeauty.Api.csproj -c Debug 2>&1 | grep -c "Areas.Admin.*error"
```

Must print `0`. The Api project as a whole will still fail to build until Phase 5 replaces the
`Endpoints/*.cs` files — that is expected; this gate only asserts the admin area is clean.

---

## 9. Phase 5 — Storefront Minimal API → `[ApiController]` controllers

### 9.1 CREATE `src/LumaBeauty.Api/Common/ApiControllerBase.cs`

```csharp
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Common;

/// <summary>
/// The base of every JSON API controller. It answers in the one shape the storefront reads: the value itself on
/// success, RFC 7807 problem details on failure, both produced by <see cref="ApiResults"/> so a controller and a
/// minimal endpoint cannot drift apart.
/// <para>
/// Forgery protection for /api is the <see cref="AntiforgeryValidationMiddleware"/>, which runs for every unsafe
/// request whatever endpoint it reaches. The MVC filter is switched off here so a request is never checked twice
/// and a failed check always produces problem details rather than MVC's own 400.
/// </para>
/// </summary>
[ApiController]
[IgnoreAntiforgeryToken]
public abstract class ApiControllerBase : ControllerBase
{
    /// <summary>Unwraps a use-case answer: the value with <paramref name="successStatus"/>, or problem details.</summary>
    protected IActionResult FromResult<T>(Result<T> result, int successStatus = StatusCodes.Status200OK) =>
        result.IsSuccess
            ? StatusCode(successStatus, result.Value)
            : ProblemFrom(result.Error!);

    /// <summary>
    /// Answers an <see cref="AppError"/> as problem details, with the status its code maps to.
    /// </summary>
    /// <remarks>
    /// Named <c>ProblemFrom</c>, not <c>Problem</c>: <see cref="ControllerBase"/> already has four
    /// <c>Problem(...)</c> overloads whose parameters are all optional strings, and a second one taking a single
    /// reference type is the kind of overload set that resolves to the wrong member after an innocent edit.
    /// </remarks>
    protected IActionResult ProblemFrom(AppError error, int? statusOverride = null)
    {
        var status = statusOverride ?? ApiResults.StatusFor(error.Code);

        if (error.Code == ErrorCodes.CheckoutInProgress)
        {
            Response.Headers.RetryAfter = "2";
        }

        return new JsonResult(ApiResults.BuildPayload(HttpContext, error, status))
        {
            StatusCode = status,
            ContentType = "application/problem+json"
        };
    }
}
```

> **Notes for the implementer**
>
> - `ApiResults.StatusFor` and `ApiResults.BuildPayload` are already `public static`. Reusing them
>   is what keeps invariant 1 true.
> - There is **no** `Ok<T>` helper. Use the inherited `ControllerBase.Ok(object?)` — it produces an
>   `OkObjectResult`, serialized with the MVC JSON options fixed in §9.2(a), which is byte-identical
>   to what `Results.Ok(...)` writes today.
> - `RouteIdParameterConvention` (`Program.cs:59`) binds a parameter called `id` to the route, but
>   **only for subclasses of `AdminControllerBase`**. API controllers are not covered, so write
>   `[FromRoute] string id` explicitly on every route-id parameter.

### 9.2 EDIT `src/LumaBeauty.Api/Program.cs` — four changes

**(a) MVC must get the UTC date converter and the problem-details validation shape.**

Current (line 56):

```csharp
builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
    options.Conventions.Add(new RouteIdParameterConvention());
});
```

Replace with:

```csharp
builder.Services
    .AddControllersWithViews(options =>
    {
        options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
        options.Conventions.Add(new RouteIdParameterConvention());
    })
    // ConfigureHttpJsonOptions above only reaches minimal endpoints. Controllers read these options, and without
    // the converter a timestamp SQL Server returns as Unspecified would lose its trailing Z.
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new UtcDateTimeJsonConverter()));

// A model-binding failure on an API controller must look like every other API failure, not like MVC's own
// ValidationProblemDetails, which the storefront's error reader does not understand.
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var fields = context.ModelState
            .Where(entry => entry.Value is { Errors.Count: > 0 })
            .ToDictionary(
                entry => entry.Key.Length == 0 ? "request" : char.ToLowerInvariant(entry.Key[0]) + entry.Key[1..],
                entry => entry.Value!.Errors
                    .Select(error => string.IsNullOrEmpty(error.ErrorMessage)
                        ? "The value is not valid."
                        : error.ErrorMessage)
                    .ToArray());

        var error = AppError.Validation(fields, "Please correct the highlighted fields");
        return new JsonResult(
            ApiResults.BuildPayload(context.HttpContext, error, StatusCodes.Status400BadRequest))
        {
            StatusCode = StatusCodes.Status400BadRequest,
            ContentType = "application/problem+json"
        };
    };
});
```

**(b) Map the controllers.** After `app.MapAdminEndpoints();` (line 386) and **before**
`app.MapAreaControllerRoute(...)`, add:

```csharp
// Attribute-routed JSON API controllers (/api/v1/...). Mapped before the area route and before the /api
// fallback, which would otherwise answer every one of them with a 404 problem document.
app.MapControllers();
```

**DO NOT** place `app.MapControllers()` after `app.MapFallback("/api/{**slug}", ...)`.

**(c) Add the usings** at the top of `Program.cs`:

```csharp
using LumaBeauty.Api.Common;   // already present — confirm
```

(`ApiBehaviorOptions` comes from `Microsoft.AspNetCore.Mvc`, already imported at line 16.)

**(d) Delete the `MapXxxEndpoints()` calls** as each endpoint file is converted — one at a time,
so the build stays green between controllers.

### 9.3 Conversion recipe, endpoint → action

| Minimal API | Controller |
|---|---|
| `group.MapGet("/products", ...)` on `MapGroup("/api/v1")` | `[Route("api/v1")]` on the class, `[HttpGet("products")]` on the action |
| lambda parameter `string? search` | `[FromQuery] string? search` |
| lambda parameter `HandlerClass handler` | **delete** — use the class's `IMediator` |
| lambda parameter `HttpContext context` | **delete** — use the base class's `HttpContext` |
| `ApiResults.From(result, context)` | `FromResult(result)` |
| `ApiResults.Problem(context, error)` | `ProblemFrom(error)` |
| `Results.Ok(new { ... })` | `Ok(new { ... })` — **keep the anonymous object identical** |
| `Results.Json(value, statusCode: 201)` | `FromResult(result, StatusCodes.Status201Created)` |
| `.RequireAuthorization("Customer")` on the group | `[Authorize(Policy = "Customer")]` on the class |
| `.RequireRateLimiting("checkout")` on one route | `[EnableRateLimiting("checkout")]` on that action |
| `.WithName("GetProducts")` | `[ActionName]` is **not** the same — use `[HttpGet("products", Name = "GetProducts")]` |
| `.WithTags("Catalog")` | `[Tags("Catalog")]` on the class |

**DO NOT** change a route string, a query-parameter name, a status code, or the shape of an
anonymous response object. The storefront and the e2e tests read them literally.

**What stays in the controller.** "Thin" means no business logic — it does **not** mean no HTTP
logic. These remain in the action, exactly as they are in the endpoint today:

- reading `X-Idempotency-Key` and refusing the request when it is missing
  (`CheckoutEndpoints.cs:38-46`);
- renewing and re-issuing the guest cookie after a successful order
  (`CheckoutEndpoints.cs:62-87`);
- `HasFormContentType` / `ReadFormAsync` / `IFormFile` handling for `POST /api/v1/admin/images`
  (`AdminEndpoints.cs:258-274`) — in a controller this becomes `[FromForm] IFormFile? file`, and
  the two refusals stay as `ProblemFrom(AppError.Validation(...))` with the **same messages**;
- cookie sign-in/sign-out through `BrowserSession` in `AuthController`.

### 9.4 Worked example — CREATE `src/LumaBeauty.Api/Controllers/CatalogController.cs`

```csharp
using LumaBeauty.Api.Common;
using LumaBeauty.Application.Catalog;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using Microsoft.AspNetCore.Mvc;

namespace LumaBeauty.Api.Controllers;

/// <summary>The storefront's read-only catalogue: products, one product, and the reference lists the filters use.</summary>
[Route("api/v1")]
[Tags("Catalog")]
public sealed class CatalogController : ApiControllerBase
{
    private readonly IMediator _mediator;

    public CatalogController(IMediator mediator) => _mediator = mediator;

    [HttpGet("products", Name = "GetProducts")]
    public async Task<IActionResult> GetProducts(
        [FromQuery] string? ids,
        [FromQuery] string? category,
        [FromQuery] string? brand,
        [FromQuery] string? search,
        [FromQuery] string? skinType,
        [FromQuery] string? finish,
        [FromQuery] string? coverage,
        [FromQuery] string? shadeFamily,
        [FromQuery] bool? inStock,
        [FromQuery] decimal? minPrice,
        [FromQuery] decimal? maxPrice,
        [FromQuery] string? sort,
        [FromQuery] int? page,
        [FromQuery] int? pageSize,
        CancellationToken cancellationToken)
    {
        // Build the ProductSearchRequest exactly as CatalogEndpoints.cs lines 32-67 do today.
        var request = new ProductSearchRequest { /* copy verbatim from the endpoint */ };

        var result = await _mediator.Send(new GetProductsQuery(request), cancellationToken);
        return FromResult(result);
    }

    [HttpGet("products/{id}", Name = "GetProductDetails")]
    public async Task<IActionResult> GetProductDetails(string id, CancellationToken cancellationToken)
    {
        var result = await _mediator.Send(new GetProductDetailsQuery(id), cancellationToken);
        return FromResult(result);
    }

    [HttpGet("categories", Name = "GetCategories")]
    public async Task<IActionResult> GetCategories(CancellationToken cancellationToken)
    {
        var categories = await _mediator.Send(new GetCategoriesQuery(), cancellationToken);
        return Ok(new { categories });            // ← the exact anonymous shape of CatalogEndpoints.cs:87
    }

    [HttpGet("brands", Name = "GetBrands")]
    public async Task<IActionResult> GetBrands(CancellationToken cancellationToken)
    {
        var brands = await _mediator.Send(new GetBrandsQuery(), cancellationToken);
        return Ok(new { brands });
    }

    [HttpGet("banners", Name = "GetBanners")]
    public async Task<IActionResult> GetBanners(CancellationToken cancellationToken)
    {
        var banners = await _mediator.Send(new GetBannersQuery(ActiveOnly: true), cancellationToken);
        return Ok(new { banners });
    }
}
```

### 9.5 Files to create and delete — with the exact routes

Every path below was read out of the endpoint files. **Copy them verbatim.** Note that
`AuthEndpoints`, `CatalogEndpoints`, `CheckoutEndpoints` and `CustomerEndpoints` all group on
`/api/v1` and carry the segment (`auth/…`, `customer/…`) in the individual route — so the class
route is `api/v1`, **not** `api/v1/auth`.

| CREATE | Replaces | Class attributes |
|---|---|---|
| `Controllers/AuthController.cs` | `Endpoints/AuthEndpoints.cs` | `[Route("api/v1")]`, `[Tags("Auth")]` |
| `Controllers/CatalogController.cs` | `Endpoints/CatalogEndpoints.cs` | `[Route("api/v1")]`, `[Tags("Catalog")]` |
| `Controllers/CheckoutController.cs` | `Endpoints/CheckoutEndpoints.cs` | `[Route("api/v1")]`, `[Tags("Checkout")]` |
| `Controllers/CustomerController.cs` | `Endpoints/CustomerEndpoints.cs` | `[Route("api/v1")]`, `[Tags("Customer")]`, `[Authorize(Policy = "Customer")]` |
| `Controllers/AdminApiController.cs` | `Endpoints/AdminEndpoints.cs` | `[Route("api/v1/admin")]`, `[Tags("Admin")]`, `[Authorize(Policy = "Admin")]` |

#### `AuthController` — `[Route("api/v1")]`

| Action attribute | Extra attributes | Source |
|---|---|---|
| `[HttpGet("auth/csrf", Name = "GetCsrfToken")]` | — | `AuthEndpoints.cs:24` |
| `[HttpPost("auth/register", Name = "Register")]` | `[EnableRateLimiting("auth")]` | `:30` |
| `[HttpPost("auth/login", Name = "Login")]` | `[EnableRateLimiting("auth")]` | `:54` |
| `[HttpPost("auth/logout", Name = "Logout")]` | `[Authorize(Policy = "Customer")]` | `:76` |
| `[HttpGet("auth/me", Name = "GetCurrentUser")]` | `[Authorize(Policy = "Customer")]` | `:82` |
| `[HttpPost("auth/forgot-password", Name = "ForgotPassword")]` | `[EnableRateLimiting("auth")]` | `:100` |
| `[HttpPost("auth/reset-password", Name = "ResetPassword")]` | `[EnableRateLimiting("auth")]` | `:110` |
| `[HttpPost("guest/session", Name = "CreateGuestSession")]` | — | `:120` |
| `[HttpDelete("guest/session", Name = "DeleteGuestSession")]` | — | `:136` |

> **Re-read `AuthEndpoints.cs` before writing this controller.** The per-route
> `.RequireRateLimiting("auth")` / `.RequireAuthorization("Customer")` calls in the table above must
> match what the file actually chains onto each `Map*` call, route by route. A rate limit silently
> dropped from `auth/login` is a security regression that no test will catch.

#### `CatalogController` — `[Route("api/v1")]`, anonymous

`products`, `products/{id}`, `categories`, `brands`, `banners`. See §9.4.

#### `CheckoutController` — `[Route("api/v1")]`

| Action attribute | Extra attributes | Source |
|---|---|---|
| `[HttpPost("checkout/quote", Name = "QuoteCheckout")]` | — | `CheckoutEndpoints.cs:15` |
| `[HttpPost("orders", Name = "PlaceOrder")]` | `[EnableRateLimiting("checkout")]` | `:27` |
| `[HttpGet("orders/{id}", Name = "GetOrder")]` | — | `:96` |
| `[HttpPost("orders/{id}/cancel", Name = "CancelOrder")]` | `[Authorize(Policy = "Customer")]` | `:112` |
| `[HttpGet("checkout/attempts/{idempotencyKey}", Name = "GetCheckoutAttempt")]` | — | `:131` |

`PlaceOrder` answers **201 Created** for a new order and **200 OK** for a duplicate
(`CheckoutEndpoints.cs:89-93`). Preserve that branch exactly.

#### `CustomerController` — `[Route("api/v1")]`, `[Authorize(Policy = "Customer")]` on the class

`customer/orders`, `customer/addresses` (GET/POST), `customer/addresses/{id}` (DELETE),
`customer/wishlist` (GET), `customer/wishlist/{productId}` (PUT/DELETE).

#### `AdminApiController` — `[Route("api/v1/admin")]`, `[Authorize(Policy = "Admin")]` on the class

| Action attribute | Source |
|---|---|
| `[HttpGet("metrics", Name = "GetAdminMetrics")]` | `AdminEndpoints.cs:21` |
| `[HttpGet("orders", Name = "GetAdminOrders")]` | `:29` |
| `[HttpPatch("orders/{id}/status", Name = "ChangeOrderStatus")]` | `:64` |
| `[HttpPost("orders/{id}/payment/collect", Name = "CollectPayment")]` | `:80` |
| `[HttpGet("products", Name = "GetAdminProducts")]` | `:96` |
| `[HttpGet("products/{id}", Name = "GetAdminProduct")]` | `:137` |
| `[HttpPost("products", Name = "CreateProduct")]` | `:149` |
| `[HttpPut("products/{id}", Name = "UpdateProduct")]` | `:161` |
| `[HttpDelete("products/{id}", Name = "ArchiveProduct")]` | `:174` |
| `[HttpPost("inventory/adjust", Name = "AdjustInventory")]` | `:186` |
| `[HttpGet("discounts", Name = "GetDiscounts")]` | `:201` |
| `[HttpPost("discounts", Name = "CreateDiscount")]` | `:209` |
| `[HttpDelete("discounts/{code}", Name = "ArchiveDiscount")]` | `:221` |
| `[HttpGet("banners", Name = "GetAdminBanners")]` | `:233` |
| `[HttpPut("banners", Name = "SaveBanners")]` | `:241` |
| `[HttpPost("images", Name = "UploadImage")]` | `:253` |

`UploadImage` answers **201 Created** with `new { url = ... }` (`AdminEndpoints.cs:278`).
`UploadImageTests` posts multipart to `/api/v1/admin/images` and reads that body — keep both.

**DELETE** each `Endpoints/*.cs` file and its `app.MapXxxEndpoints();` line only after the
replacement controller builds and its integration tests pass. One file per commit.

> `AdminApiController` **must not** inherit `AdminControllerBase` (invariant 10) and must not
> carry `[AdminNav]`, or it will appear in the admin menu.

### 9.6 Route-casing check

`Program.cs:61` sets `options.LowercaseUrls = true`. That affects **generated** URLs only, not
matching — attribute routes match case-insensitively. No action needed, but do not "fix" casing.

### 9.7 GATE

```bash
dotnet build -c Debug
dotnet test tests/LumaBeauty.IntegrationTests -c Debug
```

Every integration test must pass **unchanged**. If one fails, the wire contract moved — fix the
controller, not the test.

---

## 10. Phase 6 — Unit of work & repository tightening

Only three real defects exist. Fix those; **do not** restructure what already works.

### 10.1 Defect 1 — handlers that mutate and never save

Find them:

```bash
grep -rn "_unitOfWork\|IUnitOfWork" src/LumaBeauty.Application --include=*.cs
```

For every handler that takes `IUnitOfWork`, confirm `SaveChangesAsync` is called **exactly once**,
on the success path, **after** all mutations. If a handler mutates through a repository and never
saves, add the save. If it saves twice, collapse to one.

### 10.2 Defect 2 — repositories that save when they should not

A repository method may own its save **only** when the save is the guard itself, i.e. the method
answers a question only the database can answer:

| Keep saving inside (guarded) | Must not save inside |
|---|---|
| `IBrandRepository.TryAddAsync` / `TrySaveAsync` / `TryDeleteAsync` | plain `AddAsync` / `UpdateAsync` / `RemoveAsync` |
| `IProductRepository.TryDeductStockAsync` / `TryAdjustStockAsync` | |
| `IOrderRepository.TryMarkCancelled` / `TryTransitionStatus` / `TryCollectPayment` | |
| `ICategoryRepository` equivalents | |

Audit every public method in `src/LumaBeauty.Infrastructure/Repositories/*.cs`. Any
`SaveChangesAsync` inside a method **not** named `Try*` must be removed and the caller must
call `IUnitOfWork.SaveChangesAsync`.

**DO NOT** convert a `Try*` method into read-then-write. The `Try*` shape exists to close a race.

### 10.3 Defect 3 — document the boundary

Add to `src/LumaBeauty.Application/Common/Abstractions.cs`, above `IUnitOfWork`:

```csharp
/// <summary>
/// The write boundary. A use case stages its changes through repositories and then saves once, so a half-finished
/// change is never visible.
/// <para>
/// A repository method named <c>Try…</c> is the exception: it is a single guarded statement that saves itself,
/// because its answer — "the database refused this" — only exists after the write is attempted. Calling
/// <see cref="SaveChangesAsync"/> again after one of those is harmless (nothing is pending) but unnecessary.
/// </para>
/// <para>
/// Work that spans more than one aggregate, or that must survive a transient failure, goes through
/// <see cref="ITransactionRunner"/> instead, which owns the transaction and the retry decision.
/// </para>
/// </summary>
```

### 10.4 What **not** to do

- **DO NOT** add `IRepository<TEntity, TKey>` / `IReadStore<,>` / `IWriteStore<,>`.
  The reference's generic stores cannot express `TryDeductStockAsync`, and the specific interfaces
  are already the right abstraction.
- **DO NOT** add a transaction pipeline behaviour. `ITransactionRunner` already owns that, with a
  commit-outcome contract a generic behaviour would silently lose.
- **DO NOT** move read queries behind repositories. The `I*ReadQueries` split is deliberate CQRS-lite.

### 10.5 GATE

```bash
dotnet test tests/LumaBeauty.IntegrationTests -c Debug --filter "FullyQualifiedName~Concurrency|FullyQualifiedName~Transaction|FullyQualifiedName~Inventory"
```

All must pass.

---

## 11. Phase 7 — Tests and documentation

### 11.1 EDIT `tests/LumaBeauty.IntegrationTests/DependencyRegistrationTests.cs`

Replace `Every_application_handler_can_be_created`:

```csharp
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
```

Add the using: `using LumaBeauty.Application.Common.Mediation;`

### 11.2 CREATE a test that enforces the cutover

Append to `tests/LumaBeauty.UnitTests/ArchitectureTests.cs`:

```csharp
    [Fact]
    public void Controllers_reach_the_application_only_through_the_mediator()
    {
        var offenders = typeof(LumaBeauty.Api.Common.ApiControllerBase).Assembly.GetTypes()
            .Where(type => typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(type)
                || typeof(Microsoft.AspNetCore.Mvc.Controller).IsAssignableFrom(type))
            .SelectMany(type => type.GetConstructors())
            .SelectMany(constructor => constructor.GetParameters())
            .Where(parameter => parameter.ParameterType.Name.EndsWith("Handler", StringComparison.Ordinal))
            .Select(parameter => $"{parameter.Member.DeclaringType!.Name}({parameter.ParameterType.Name})")
            .ToList();

        Assert.Empty(offenders);
    }
```

This requires `tests/LumaBeauty.UnitTests/LumaBeauty.UnitTests.csproj` to reference
`src/LumaBeauty.Api/LumaBeauty.Api.csproj`. Add it.

### 11.3 CREATE one behaviour test for the validation rule (D5)

`tests/LumaBeauty.UnitTests/ValidationBehaviorTests.cs`:

```csharp
using FluentValidation;
using LumaBeauty.Application.Common;
using LumaBeauty.Application.Common.Mediation;
using LumaBeauty.Application.Common.Validation;

namespace LumaBeauty.UnitTests;

public sealed class ValidationBehaviorTests
{
    private sealed record Probe(string? Name) : IRequest<Result<string>>;

    private sealed class ProbeValidator : AbstractValidator<Probe>
    {
        public ProbeValidator() =>
            RuleFor(probe => probe.Name).NotEmpty().WithMessage("A name is required.").OverridePropertyName("name");
    }

    [Fact]
    public async Task A_refused_request_answers_with_field_errors_and_never_throws()
    {
        var behavior = new ValidationBehavior<Probe, Result<string>>([new ProbeValidator()]);

        var answer = await behavior.Handle(
            new Probe(null),
            () => throw new InvalidOperationException("The handler must not run."),
            CancellationToken.None);

        Assert.False(answer.IsSuccess);
        Assert.Equal(ErrorCodes.ValidationFailed, answer.Error!.Code);
        Assert.Equal(["A name is required."], answer.Error.Fields!["name"]);
    }

    [Fact]
    public async Task An_accepted_request_reaches_its_handler()
    {
        var behavior = new ValidationBehavior<Probe, Result<string>>([new ProbeValidator()]);

        var answer = await behavior.Handle(
            new Probe("Luma"), () => Task.FromResult(Result<string>.Ok("ran")), CancellationToken.None);

        Assert.True(answer.IsSuccess);
        Assert.Equal("ran", answer.Value);
    }
}
```

Both assertions defend observable contract: the first proves a validation failure is a value
(D5) and that the handler is skipped; the second proves a valid request is not blocked.

**DO NOT** add a test per validator rule. Rules are covered by the integration tests that post
the forms.

### 11.4 Documentation

- `backend/README.md` — replace the "handlers are injected directly" description with the
  mediator flow. One paragraph, no diagram.
- `backend/LumaBeauty_Agent_Runbook.md` — update the "add a use case" recipe to:
  request record + handler in one file, optional validator in `Validators/`, no DI line needed.
- `backend/PLAN.md` — mark the relevant section done.

### 11.5 Final GATE

```bash
dotnet build -c Debug
dotnet test tests/LumaBeauty.UnitTests -c Debug
dotnet test tests/LumaBeauty.IntegrationTests -c Debug
pwsh ./scripts/Update-SchemaScript.ps1 -Check     # must report no drift
```

Then exercise the running application:

```bash
dotnet run --project src/LumaBeauty.Api
```

- `GET /api/v1/products?page=1&pageSize=4` → 200, bare JSON, same shape as before.
- `GET /api/v1/products/does-not-exist` → 404, `application/problem+json`, `errorCode: "NotFound"`.
- `POST /api/v1/auth/login` without a CSRF token → `errorCode: "CsrfVerificationFailed"`.
- `/admin/brands` → list renders; create with an empty name shows the field error under the input,
  not a 400 page. **This is the D5 check — do not skip it.**
- `/admin` navigation still lists every section.

---

## 12. Gated / optional work — do **not** start without explicit approval

### 12.1 `ApiResponse<T>` envelope (KACCC's `{ success, data, errors }`)

**Breaks the storefront.** `FrontEnd/src/api/httpClient.ts:200` does `return payload as T`.
Adopting the envelope requires, at minimum:

- `FrontEnd/src/api/httpClient.ts` — unwrap `.data`, read `.errors`
- `FrontEnd/src/api/api.ts` — every typed call site
- `FrontEnd/tests/e2e/harness/api.ts` and every e2e spec
- every `*IntegrationTests` assertion on a response body

Benefit over the current RFC 7807 contract: none. RFC 7807 is the standard; the envelope is not.
**Recommendation: do not do this.**

### 12.2 One folder per use case (KACCC's `UseCases/<Aggregate>/<Commands|Queries>/<Name>/`)

A pure `git mv` pass, worth doing **only after Phase 7 is green**, and only as a standalone
commit with no content changes, so the diff stays reviewable:

```
Application/UseCases/Brands/Commands/CreateBrand/CreateBrandCommand.cs
Application/UseCases/Brands/Commands/CreateBrand/CreateBrandCommandValidator.cs
Application/UseCases/Brands/Queries/GetBrands/GetBrandsAdminQuery.cs
```

Namespaces must follow the folders. Nothing else changes — DI is by interface, not by namespace.

### 12.3 Fine-grained permissions (`[RequirePermission(...)]`)

LumaBeauty has two roles. The reference's permission system (policy provider + claim per
`resource.action` + per-module resolver) is a separate feature, not a refactor. Out of scope.

---

## Appendix A — Verification command reference

| Purpose | Command |
|---|---|
| Build everything | `dotnet build -c Debug` |
| Build one layer | `dotnet build src/LumaBeauty.Application/LumaBeauty.Application.csproj -c Debug` |
| Unit tests | `dotnet test tests/LumaBeauty.UnitTests -c Debug` |
| Integration tests | `dotnet test tests/LumaBeauty.IntegrationTests -c Debug` |
| One test class | `dotnet test tests/LumaBeauty.IntegrationTests -c Debug --filter "FullyQualifiedName~AdminBrandPageTests"` |
| Schema drift | `pwsh ./scripts/Update-SchemaScript.ps1 -Check` |
| Run the app | `dotnet run --project src/LumaBeauty.Api` |
| Find leftover direct handler calls | `grep -rn "\.HandleAsync(" src/` |
| Find leftover handler injections | `grep -rn "Handler " src/LumaBeauty.Api --include=*.cs` |

---

## Appendix B — Phase checklist

- [ ] **P1** Mediation kernel: 4 contracts in Application, `Mediator` in Infrastructure, DI rewritten
- [ ] **P2** FluentValidation 12.1.1 added, `ResultFailure<T>`, `ValidationBehavior<,>`, validators registered
- [ ] **P3** 81 use cases implement `IRequestHandler<,>` (79 classes, with `GetReferenceDataQueryHandler` split into 3); 81 request records; 3 handler-to-handler deps use `IMediator`
- [ ] **P4** 12 admin MVC controller classes (13 files) inject only `IMediator`
- [ ] **P5** 5 endpoint files → 5 `[ApiController]` controllers; `app.MapControllers()` placed correctly; MVC JSON options fixed
- [ ] **P6** Save-boundary audit done; `Try*` guards untouched
- [ ] **P7** `DependencyRegistrationTests` updated; cutover architecture test added; `ValidationBehaviorTests` added; docs updated
- [ ] **Final** Full build, both test projects, schema-drift check, manual smoke of `/api/v1` + `/admin`

---

## Appendix C — The single most common way to get this wrong

```csharp
// WRONG — this is what the reference does, and it destroys LumaBeauty's error contract.
if (!validationResult.IsValid)
    throw new ValidationException(validationResult.Errors);
```

A thrown validation failure reaches `GlobalExceptionHandler`, which has no case for it and
answers **500 InternalError**. The Razor admin form loses every field message and the storefront
loses `problem.errors`. Validation failures are **values**:

```csharp
// RIGHT
return ResultFailure<TResponse>.Create!(AppError.Validation(fields, "Please correct the highlighted fields"));
```

---

## 13. Decisions taken during implementation

### 13.1 Where a validator lives, and where a rule does not become one

FluentValidation validators were written for the two use cases that own their whole rule set:

- `Administration/Validators/BrandCommandValidators.cs` — `CreateBrandCommandValidator`,
  `UpdateBrandCommandValidator` (shape, shared through `BrandWriteValidator<TCommand>`).
- `Administration/Validators/CategoryCommandValidators.cs` — `CreateCategoryCommandValidator`,
  `UpdateCategoryCommandValidator`. The slug rules exist only on create, because a slug never changes.

`BrandRules.Check` and `CategoryRules.Check` were **deleted**; each helper keeps only a `Normalize` method that
returns the tidied values the handler stores. A rule is never written twice.

Three rule sets deliberately did **not** become validators. This is the §6.8 boundary applied, not an omission:

| Rule set | Why it stays where it is |
|---|---|
| `AddressValidator` | Three callers compose it differently: checkout uses the message "Please complete all required shipping information", the address book "…address information", and the admin order-entry path prefixes every field with `address.` and layers column-length limits on top. Three near-duplicate validators would be worse than one shared pure function. |
| `BannerRules` | Its category check is a database lookup on an entity the handler loads. Cross-aggregate, checked inside the use case. |
| `DiscountTerms` | Needs the request plus previously-loaded state. |

The rule for a new use case: **a pure shape/range/format check on the request is a validator; anything that needs
loaded state, a database answer, or a per-caller composition stays in the handler.**

### 13.2 Two framework behaviours that had to be switched off

`[ApiController]` is not behaviour-neutral. Two of its defaults would have changed the wire contract, and both are
disabled with the reason written beside them in `Program.cs`:

1. **Implicit required on non-nullable reference types.** Without
   `MvcOptions.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true`, a missing non-nullable DTO
   property is answered with a 400 before the use case runs. Creating a banner carries `id: null` by design, and the
   address book relies on the address validator's own messages. 24 integration tests failed on exactly this.
2. **MVC's own antiforgery filter.** `ApiControllerBase` carries `[IgnoreAntiforgeryToken]`, because
   `AntiforgeryValidationMiddleware` already guards every unsafe `/api` request and answers with the documented
   `CsrfVerificationFailed` problem document. Leaving both active would check every request twice and produce two
   different failure shapes.

Also required: `AddJsonOptions(... UtcDateTimeJsonConverter ...)`. `ConfigureHttpJsonOptions` reaches minimal endpoints
only, so without it every controller response would lose the trailing `Z` on a UTC timestamp.

### 13.3 What replaced the endpoints

`Endpoints/*.cs` were deleted. The five files became five controllers under `src/LumaBeauty.Api/Controllers/` with the
same routes, names, status codes and anonymous response shapes: `AuthController`, `CatalogController`,
`CheckoutController`, `CustomerController`, `AdminApiController`. `app.MapControllers()` is mapped after the endpoint
groups were removed and **before** the `MapFallback("/api/{**slug}")`, which would otherwise answer every controller
route with a 404 problem document.

HTTP concerns stayed in the controllers rather than moving into handlers: the `X-Idempotency-Key` check, the guest
cookie re-issue after an order, the multipart image upload, and cookie sign-in.

### 13.4 The layout of a use case (the reference's `GetAllBooksPaginatedQuery` pattern)

Every use case is one file holding exactly two types — the request record and its sealed handler — at

```
Application/UseCases/<Aggregate>/<Queries|Commands>/<Name>/<Name>Query.cs      (or <Name>Command.cs)
namespace LumaBeauty.Application.UseCases.<Aggregate>.<Queries|Commands>.<Name>;
```

Seventeen aggregates: Auth, Products, Brands, Categories, Banners, Discounts, Images, Stock, Competitors, Customers,
Addresses, Wishlist, Checkout, Orders, OrderEntry, Reports, Dashboard. What an aggregate's use cases share lives beside
them: `<Aggregate>/Common/` (the `internal` rule and error-code helpers that used to be tucked inside the handler
files) and `<Aggregate>/Validators/`. A controller's using list is now one line per thing it can ask for, as in the
reference `BooksController`.

Public DTOs and read ports are not use cases and did not move: they stay in `Application/<Area>/…Contracts.cs` in
their original namespaces, so Infrastructure's implementations needed no renames. The old `*Handlers.cs` files are gone;
the namespaces `LumaBeauty.Application.Catalog` and `…Customers` no longer exist.

Handler shape, matching the reference: block-bodied constructor; `Handle(` with one parameter per line;
`=>` on its own line for a pass-through; the request parameter is named `query` for a query and `command` for a
command; a body that took several properties reads them one by one (`var id = command.Id;`).
`ArchitectureTests.Every_use_case_follows_the_layout_its_name_dictates` and
`Validators_live_beside_the_use_cases_of_their_aggregate` enforce this, so a misplaced or misnamed use case fails the build.

**Queries carry their filter values flat.** Eleven list, search and report queries used to wrap a request DTO
(`GetStockListQuery(StockListRequest Request)`); they now carry the values, the controller passes them one by one, and
the read port that serves them takes the query itself (`IStockListReadQueries.SearchAsync(GetStockListQuery query, …)`),
exactly as the reference passes `GetAllBooksPaginatedQuery` to `IBookReadStore`. Nine request DTOs were deleted
(`StockListRequest`, `StockLedgerRequest`, `CompetitorListRequest`, `AdminOrderSearchRequest` and the five report
requests). A handler that normalises its input does it on the query: `query with { Page = Paging.ClampPage(query.Page) }`.

Three deliberate exceptions:

| Kept as it was | Why |
|---|---|
| `ProductSearchRequest` | It is the read model's criteria object, shared by the storefront list, the admin list and `IProductReadQueries`. Both queries are flat; each handler *builds* the criteria from its query. That also moved a rule into the right place: the storefront query has no `Status`, and its handler pins `Status = "published"` — the controller no longer decides which products a shopper may see. The admin query keeps `IncludeVersions`, because the JSON endpoint sets it and the MVC page does not. |
| `QuoteCheckoutQuery(QuoteCheckoutRequest Request)` | It arrives as a request body, so it wraps it the way `CreateBookCommand(CreateOrUpdateBookRequest Request)` does. The same holds for every command that carries a body. |
| `Result<T>` instead of a bare response plus exceptions | Unchanged from §3: the wire contract is frozen and validation failures are values (D5). |

### 13.5 Two corrections found while doing 13.4

- `AdminAreaRulesTests.Controllers_reach_data_only_through_application_handlers` forbade `\b\w*(?:ReadQueries|Queries)\b`
  to keep controllers off the read ports (`IProductReadQueries`). With a zero-length prefix it also matched the bare word
  `Queries` in `using …UseCases.Brands.Queries.GetBrandAdmin;`. The prefix is now required (`\w+`), so ports are still
  forbidden and the namespace segment the reference layout mandates is not.
- The category validators of §13.1 read `input.Name.En`, but `Name` and `Description` are nullable and the `CategoryRules.Check`
  they replaced read `input.Name?.En`. A body that omitted the whole object crashed inside FluentValidation instead of being
  refused. The selectors are null-safe again (an expression tree cannot use `?.`, so they coalesce to an empty
  `LocalizedDto`), pinned by `CategoryValidatorTests`.

## 14. Files: images and documents, the `document` schema, localized messages

The image upload that lived in `AdminApiController` (`POST /api/v1/admin/images`, §9.5) was replaced by a files feature.
The route is gone (clean cutover) and nothing aliases it.

| Decision | Why |
|---|---|
| One controller, `FilesController` (`POST /api/v1/files/images`, `POST /api/v1/files/documents`, `GET /api/v1/files/{id}`, `GET /api/v1/files`), and the use cases `UploadFileCommand`, `DownloadFileQuery`, `GetStoredFilesPaginatedQuery` | Every caller uploads in one place. The answer keeps `url` and adds `id, kind, fileName, contentType, sizeBytes, uploadedAtUtc`; the listing is the same row shape, so one `Describe` builds both. |
| Where files live is the `FileStorage` section of appsettings: `RootPath`, with `images` and `documents` beneath it | One value moves everything. Outside Development it is required, absolute and outside the application folder (`ProductionSettings`), because a redeploy replaces that folder. `Uploads:*` is removed, not aliased: a host that still has it is stopped at startup by a message naming the new key. |
| A row holds a kind and a generated name, never a path | Moving the folder is then a settings change and no data moves. Files stored before this change keep their `/media/<name>` URLs when copied into `images/`; they have no row. |
| Records are in schema `document` (`document.Files`, migration `AddFileStorage`) | File metadata stays grouped, grantable and movable on its own. The runtime role (`db_datareader`/`db_datawriter`) already covers it; `verify-runtime-permissions.sql` proves it can read, insert and delete there and cannot create objects, and `DeploymentScriptTests` runs the script as the deployment identity, which is how the `CREATE SCHEMA` right was shown to be sufficient. |
| What a file is, is decided by its bytes (`FileSignatures`); the declared type only has to be an acceptable one | A renamed script is the realistic attack. Documents are PDF, DOCX and XLSX (by the main part of their package), CSV and plain text (any text free of binary control bytes, with no encoding demanded, because Excel on an Arabic Windows machine writes Windows-1256). Legacy `.doc`/`.xls` are refused: an OLE header cannot tell a document from an installer. |
| Images are public files at `/media`; documents are private | A document leaves the server only through `GET /api/v1/files/{id}`: an administrator, as an attachment, with its real content type and `nosniff`. Serving `documents/` as static files would make every upload public by its URL. |
| Limits are code (`FilePolicy`): 5 MB images, 8 MB documents | They are part of what the application promises, not a knob. 8 and not 10 because the whole request is capped at 10 MB (Kestrel and IIS), and a limit the transport refuses first is no limit. |
| The file is written before its record, and deleted if the record cannot be saved | A row that points at nothing breaks every reader; an orphan file is litter. The write goes to a `.tmp` name and is moved into place, so the static-file middleware never serves half a file. |
| The validator judges what is known before the bytes are read (a file was sent, its declared type is acceptable, its declared size is within the limit); the handler judges the bytes | The same split as §13.1: a rule that needs the data stays with the code that has it. Both report on the field `file`, which is what the storefront and the pages read. |
| A refusal with exactly one problem uses that problem as its summary (`ValidationBehavior`) | RFC 7807 `detail` is specific to the occurrence, and it keeps what the old upload answered (`detail` was the message). Several problems get a summary in the language of the request. |
| The administration forms upload through the API too, from the page (`_Uploader.cshtml` + `file-upload.js`), and post only an address | The alternative — posting the file with the form and sending the same command in-process (`FileUploadExtensions`) — kept the rules the same but not the behaviour: no preview of what was actually stored, a whole form re-posted to learn a picture was refused, and a second code path to keep in step. Now there is one. `IFormFile` is gone from the area, with `ImageFile`, `LogoFile`, `Uploads` and every `enctype`. The cost is that uploading needs JavaScript (pasting an address does not), and that a picture stored for a form that is then abandoned is never cleaned up. |
| The library (`GET /api/v1/files`, `Catalog → Files`, and the storefront admin's Files tab) lists but does not delete | Listing is what makes a document reachable at all and an image reusable. Deleting is not safe without knowing who points at a file — products, categories, brands and banners hold addresses as text — so it is left out rather than guessed at. |
| `admin.js` sends `Accept-Language: en` with every request it makes to the API | The pages are English by decision (§14.1). Without this, an administrator whose browser prefers Arabic would read an English page and an Arabic refusal from the same control. |

### 14.1 Localization

- The caller's `Accept-Language` (`en` or `ar`) sets the request's **UI culture** (`ApiLocalization`, the first middleware after
  forwarded headers, so the exception handler runs inside it and words its answers in the failed request's language). The
  formatting culture stays `en-US`, and the header is the only provider: a query string or cookie cannot change a language.
  Administration pages are unchanged: their culture is pinned and they stay English.
- Messages are resource files read through `IStringLocalizer<T>`: `ApplicationMessages(.ar).resx` (Application, which references only
  the abstractions package) and `ApiMessages(.ar).resx` (Api: the pipeline's answers and the `title` of every error code). A key is a
  constant (`FileMessages`, `ValidationMessages`, `ErrorMessages`); `MessageCatalogTests` fails the build for a key without English
  or Arabic text, text without a key, a placeholder the two languages disagree about, or an "Arabic" text with no Arabic letter.
- The storefront sends `Accept-Language` from the language its visitor chose (`luma_language`), because a browser's own header is
  the browser's language, not the page's. The administration pages ask for `en` (`admin.js`), so the uploader's refusals are in
  the language of the page showing them.
- **Not done, deliberately:** the messages the older use cases word themselves (catalog, checkout, orders, brands, categories,
  banners, discounts …) are still English whatever was asked. They are the same kind of change per message — a key, two texts,
  `_text[key]` — and are best moved one use case at a time with their tests.
