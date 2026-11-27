# LumaBeauty — Backend Implementation Plan

ASP.NET Core 10 Web API · EF Core 10 · SQL Server 2022 · Clean Architecture · Repository + Unit of Work

> Name confirmed from the existing project: **Luma Beauty** (`metadata.json` → `"name": "Luma Beauty"`,
> order numbers `LUM-######`, storage keys `luma_*`). Solution namespace: `LumaBeauty`.

---

## 0. Verified environment

| Component | Detected | Consequence |
|---|---|---|
| .NET SDK | `10.0.301` (runtimes 10.0.9) | ASP.NET Core 10 + EF Core 10 as specified — no downgrade needed |
| SQL Server | 2022 Developer Edition `16.0.1000.6`, default instance `localhost`, Windows auth OK | Real engine: `rowversion`, explicit transactions, check constraints, `READCOMMITTED` conflict tests are all exercisable |
| Server collation | `SQL_Latin1_General_C` | Arabic needs `NVARCHAR` **and** an explicit Arabic collation on DB (`Arabic_100_CI_AI`) for correct sort/compare |
| Existing DB | None named Luma/beauty (18 unrelated DBs present) | Greenfield — no data-preservation obligation |
| Tooling | `dotnet-ef 10.0.5`, `nswag 14.7.1` (global) | Migrations + OpenAPI→TypeScript client generation available |
| Frontend | React 19.0.1, Vite 8.3, TS 7.0.2, Tailwind 4.3 | Already builds & runs (verified on `http://localhost:3000`) |

---

## 1. Frontend inspection report

### 1.1 What the app actually is

Single-page React 19 storefront + admin for an Egyptian cosmetics shop. **No router**: `src/App.tsx`
holds `currentView: string` with 7 views (`home`, `shop`, `wishlist`, `account`, `checkout`,
`confirmation`, `admin`) plus a `product-details` pseudo-view that opens a modal. URLs never change.

Dev hosting today: `server.ts` (Express + tsx) mounts **Vite in middleware mode** on port 3000, so the
SPA and `/api/*` are **same-origin**. `vite.config.ts` has **no proxy and no port** — this is why the
frontend hardcodes relative `/api/...` paths and uses **zero** `import.meta.env` variables.

Persistence today: a single JSON document `data/db.json` (22 products / 41 variants / 3 orders /
2 users / 3 discount codes / 2 banners / 5 categories / 6 brands), read-modify-written whole-file via a
mutable process-global cache in `server/db.ts`. No transactions, no locking, no concurrency safety.

### 1.2 Feature status verdict

| Area | Status | Evidence |
|---|---|---|
| Catalog browse / filter / sort / search | **Functional, 100 % client-side** | `ShopPage.tsx:86-159` filters a `useMemo` over all products; no query params, no pagination |
| Product detail + variant selection | **Functional** | `ProductDetailsModal.tsx:79,178,193,251` — shade picker + size picker, price from `selectedVariant.price` |
| Cart | **Functional, localStorage only** | `CartContext.tsx:24-25`; line id = `` `${product.id}_${variant.id}` `` (`:78`); never sent to server |
| Coupon apply | **Partially mocked** | `POST /api/discounts/validate` real, but response is **padded with fabricated** `expiryDate/usageLimit/currentUsage/active` (`CartContext.tsx:204-213`) |
| Checkout (COD) | **Functional** | `CheckoutPage.tsx:130` `POST /api/orders` + `X-Idempotency-Key` (`:134`) |
| Order confirmation | **Incomplete** | Order comes from in-memory `App.completedOrder` (`App.tsx:40,175`); **no fetch — unreachable after reload** |
| Account: order history, addresses | **Functional** | `AccountPage.tsx:74,114,147` (Bearer token) |
| Account: profile tab | **Incomplete** | `'profile'` union member exists (`:38`) with **no UI** |
| Order cancellation (customer) | **Missing** | No UI anywhere in `AccountPage.tsx` |
| Wishlist | **Functional, fire-and-forget** | `WishlistContext.tsx:69-79` POSTs toggle, **response never read**; seeded with hardcoded `['prod-1','prod-7','prod-14']` (`:23`) |
| Auth | **Mocked — no password** | `server.ts:209-217` looks up by e-mail only; `AuthContext.tsx:53,58` **drops the password arg** and POSTs `{ email }`; `AccountPage.tsx:262` collects a required password that is never transmitted |
| Admin dashboard (6 tabs) | **Functional** | `AdminPage.tsx` 1302 lines, 11 `/api/admin/*` calls with Bearer header |
| Admin variant editing | **Missing** | No variant CRUD UI in the product form |
| Admin image upload | **Missing** | URL strings only — no `type="file"`/`FormData` anywhere in `src/` |
| Admin banner CRUD | **Missing** | Read-only list with a hardcoded "Active" badge; `PUT /api/admin/banners` exists server-side but is unused |
| Admin Arabic entry | **Partial** | Only product **name** has an `ar` input |
| Admin access control | **Client-side only** | `AuthContext.tsx:130` + `AdminPage.tsx:335`; `App.tsx:190` renders `<AdminPage/>` with **no guard** |
| Bilingual / RTL | **Functional** | `LanguageContext.tsx` inline `en`/`ar` dictionary (~150 keys, `:11-317`), `l()` picker (`:348-351`), `document.documentElement.lang/dir` (`:329-330`), key `'luma_language'` |
| Tax / VAT | **Does not exist** | No tax field in `CartTotals`, no tax math in `shopLogic.ts` |
| Multi-currency | **Declared, unused** | `Currency = 'EGP' | 'USD'` (`types/index.ts:3`) referenced **nowhere** |

### 1.3 Business rules the backend must reproduce exactly

From `src/utils/shopLogic.ts` — **already imported by the Express server** (`server.ts:29`,
`server/db.ts:5`), so these are literally the current server rules:

```
DEFAULT_FREE_SHIPPING_THRESHOLD = 600 EGP          (:3)
DEFAULT_SHIPPING_FEE            = 50 EGP           (:4)

subtotal   = Σ max(0, unitPrice) × max(0, quantity)
discount   = applies only if: active ∧ subtotal ≥ minOrderAmount ∧ not expired ∧ (usageLimit = 0 ∨ currentUsage < usageLimit)
             percentage → min(subtotal × value / 100, maxDiscount?)
             fixed      → min(value, subtotal)
             rounded to 2 dp
deliveryFee = subtotal = 0 → 0 ; subtotal ≥ 600 → 0 ; else 50      ← uses PRE-discount subtotal
total       = max(0, subtotal − discount + deliveryFee)
lowStock    = 0 < stock ≤ 5                                        (:118)
mobile      = /^01[0125][0-9]{8}$/ after stripping spaces/dashes/parens
```

`validateShippingAddress` field rules + **exact English messages** (`:86-104`): `fullName` ≥ 3 chars,
valid Egyptian mobile, `governorate` ≥ 2, `city` ≥ 2, `streetAddress` ≥ 5.

`src/utils/shopLogic.test.ts` already pins 8 of these cases (not wired to any npm script — `package.json`
has no `test` entry). **These become the xUnit acceptance set.**

`src/utils/egyptGovernorates.ts`: 24 governorates `{ id, name: {en,ar}, shippingDays }` — **no
per-governorate fee**; `shippingDays` is display-only. Checkout `<select>` submits `name.en`.

### 1.4 Data model as it really is

- **Variants are the sellable unit.** Every product has ≥ 1 variant; SKU, price and stock are
  **per-variant, never per-product** (`db.json`, 41 variants). Product `price` is a display "from" price.
- **Orders already denormalize**: `Order.items: CartItem[]` carries `productName`, `brand`, `variantSku`,
  `shadeName`, `shadeHex`, `size`, `unitPrice`, `image` — i.e. the historical snapshot requirement is
  **already the frontend contract**.
- `Order.statusHistory[]` audit trail and `Order.stockRestored?: boolean` exactly-once flag already exist.
- **Referential integrity is by convention only**, and one edge is a trap:
  `product.brand` → `brands[].name` (**display string, not the slug id**); `product.category` →
  `categories[].id` (slug); `banner.ctaCategory` → category slug; `banner.discountCode` → code.
- Money is **plain JS integers, no currency stored anywhere**; `.env.example` has an unread `DEFAULT_CURRENCY="EGP"`.
- **No password exists in any persisted record** — proven by repo-wide grep.
- IDs are human-readable strings: `prod-1`, `var-1-2`, `ord-<ts>-<rand>`, `addr-<ts>`, order number `LUM-######`.

### 1.5 Security gaps the real backend must close

| # | Gap | Evidence |
|---|---|---|
| 1 | Login never verifies a password | `server.ts:209-217` |
| 2 | Tokens are `Math.random()` strings in a process `Map` | `server.ts:43-47` |
| 3 | `GET /api/orders/:id` has **no ownership check** — any order readable by id | `server.ts:198-204` |
| 4 | `GET /api/products?status=all` is **unauthenticated**, exposing archived products; the storefront calls it on boot | `server.ts:85`, `App.tsx:46` |
| 5 | Checkout sends **no `Authorization` header** → logged-in orders are stored as guest orders | `CheckoutPage.tsx:130-137` |
| 6 | Admin is client-side only | `App.tsx:190`, `AdminPage.tsx:335` |
| 7 | Idempotency key has **no payload fingerprint and no customer scope** | `server/db.ts:270-278` |
| 8 | Order status accepts **any transition**, incl. un-cancel re-deduction | `server/db.ts:389-446` |
| 9 | Stock decrement is unguarded read-modify-write → two buyers can both take the last unit | `server/db.ts:331-336` |
| 10 | No rate limiting, no lockout, no CORS/error middleware, no payment status | `package.json` deps |

---

## 2. Integration map — screen → contract → endpoint → use case

`BASE = /api/v1`. **Response envelopes are preserved verbatim** (`{ products }`, `{ order }`, …) so no
component has to change shape. Additions are additive fields only.

| Frontend action (file:line) | Request | Endpoint | Application use case |
|---|---|---|---|
| App boot catalog (`App.tsx:46`) | — | `GET {BASE}/products?status=published` | `GetProductsQueryHandler` |
| App boot (`App.tsx:47-49`) | — | `GET {BASE}/categories`, `/brands`, `/banners` | `GetCategories/Brands/ActiveBanners` |
| Product modal (`ProductDetailsModal`) | — | `GET {BASE}/products/{id}` | `GetProductDetailsQueryHandler` |
| Shop filters/sort (`ShopPage:86-159`) | client-side today; server params exist | `GET {BASE}/products?category&brand&search&skinType&finish&coverage&shadeFamily&sort&page&pageSize` | `GetProductsQueryHandler` (SQL paging) |
| Apply coupon (`CartContext:193`) | `{ code, subtotal }` | `POST {BASE}/discounts/validate` | `ValidateDiscountQueryHandler` |
| Place order (`CheckoutPage:130`) | `{ items:[{productId,variantId,quantity}], shippingAddress, discountCode?, customerEmail? }` + `X-Idempotency-Key` | `POST {BASE}/orders` | **`PlaceOrderCommandHandler`** |
| Confirmation (`OrderConfirmationPage`) | in-memory today | `GET {BASE}/orders/{id}` (owner **or** guest token) | `GetOrderQueryHandler` |
| Register (`AuthContext:74`) | `{ email, fullName, mobileNumber, password }` | `POST {BASE}/auth/register` | `RegisterCustomerCommandHandler` |
| Login (`AuthContext:53`) | `{ email, password }` ← **password must now be sent** | `POST {BASE}/auth/login` | `LoginCommandHandler` |
| Session rehydrate (`AuthContext:25`) | cookie | `GET {BASE}/auth/me` | `GetCurrentUserQueryHandler` |
| Logout (`AuthContext:95`) | — | `POST {BASE}/auth/logout` | `LogoutCommandHandler` |
| Order history (`AccountPage:74`) | — | `GET {BASE}/customer/orders` | `GetCustomerOrdersQueryHandler` |
| Add address (`AccountPage:114`) | `UserAddress` | `POST {BASE}/customer/addresses` | `AddCustomerAddressCommandHandler` |
| Delete address (`AccountPage:147`) | — | `DELETE {BASE}/customer/addresses/{id}` | `DeleteCustomerAddressCommandHandler` |
| Wishlist toggle (`WishlistContext:69`) | `{ productId }` | `POST {BASE}/customer/wishlist/toggle` | `ToggleWishlistCommandHandler` |
| **New**: cancel order (AccountPage) | — | `POST {BASE}/orders/{id}/cancel` | `CancelOrderCommandHandler` |
| Admin overview (`AdminPage`) | — | `GET {BASE}/admin/metrics` | `GetAdminMetricsQueryHandler` |
| Admin orders list | `?status&search&page` | `GET {BASE}/admin/orders` | `GetAdminOrdersQueryHandler` |
| Admin status change | `{ status, note? }` | `PATCH {BASE}/admin/orders/{id}/status` | `ChangeOrderStatusCommandHandler` |
| **New**: mark COD collected | `{ collectedAt? }` | `POST {BASE}/admin/orders/{id}/payment/collect` | `RecordPaymentCollectionCommandHandler` |
| Admin product create/update/delete | `Product` | `POST/PUT/DELETE {BASE}/admin/products[/{id}]` | `CreateProduct/UpdateProduct/ArchiveProduct` |
| Admin inventory adjust | `{ productId, variantId, newStock }` | `POST {BASE}/admin/inventory/adjust` | `AdjustVariantStockCommandHandler` |
| Admin discounts | — / `DiscountCode` / — | `GET/POST {BASE}/admin/discounts`, `DELETE .../{code}` | `GetDiscounts/UpsertDiscount/DeleteDiscount` |
| Admin banners | `{ banners: [] }` | `PUT {BASE}/admin/banners` | `SaveBannersCommandHandler` |
| **New**: file upload and download | multipart / — | `POST {BASE}/files/images`, `POST {BASE}/files/documents`, `GET {BASE}/files/{id}` | `UploadFileCommandHandler`, `DownloadFileQueryHandler` + `IFileStorage` |

---

## 3. Contract changes (and why each is unavoidable)

| # | Change | Reason | Frontend impact |
|---|---|---|---|
| C1 | Route prefix `/api` → `/api/v1` | Spec §10 | One constant in the new API client |
| C2 | **Auth moves to HttpOnly cookie**; `token` disappears from login/register responses | Spec §8 prefers cookies when same-origin is achievable — it is | `AuthContext` drops `localStorage['luma_token']`; client sends `credentials:'include'` |
| C3 | Login **must send the password**; registration requires a password meeting Identity policy | Gap #1 | `AuthContext.login` stops dropping its arg (`:53,58`) |
| C4 | `Order` gains `currency:"EGP"`, `paymentStatus`, `paymentCollectedAt?` | Spec §6/§7 — payment ≠ fulfilment | Additive; confirmation page may show it |
| C5 | `ProductVariant` gains `isActive: boolean` | Spec §6 | Additive; admin may expose a toggle |
| C6 | Order status transitions constrained to `Pending→Confirmed→Shipped→Delivered`, cancel only from `Pending`/`Confirmed`; **un-cancel removed** | Spec §7; current code re-deducts stock on un-cancel | Admin status dropdown renders only legal next states |
| C7 | `GET /orders/{id}` requires owner **or** `guestAccessToken` (returned once at placement) | Gap #3, spec §8 | Confirmation page keeps the token in memory/`sessionStorage`; enables reload survival |
| C8 | `status=all` / archived products become **admin-only** | Gap #4 | `App.tsx:46` switches to `?status=published`; AdminPage keeps `status=all` with credentials |
| C9 | Errors become RFC 9457 **Problem Details** with `errorCode` + `errors{field:[msg]}` + `traceId` | Spec §10 | API client maps `errors` → the same field-error map the forms already use; `errorCode` lets Arabic UI localize (English message kept as fallback) |
| C10 | Coupon validate response returns the **real** `expiryDate/usageLimit/currentUsage/active` | Removes `CartContext:204-213` fabrication | Delete the padding block |
| C11 | `POST /orders` requires idempotency key **+ stable fingerprint**; same key + different payload → `409` | Spec §7 | Key must stop being regenerated on error (`CheckoutPage:145`) |
| C12 | Product list response gains `page/pageSize/total` beside `products` | Spec §10 bounded pagination | Additive; `ShopPage` keeps client-side filtering initially |

**Deliberately *not* changed**: `LocalizedString {en,ar}` shape, `{products}/{order}/{orders}` envelopes,
string IDs (`prod-1`, `var-1-2`, `LUM-######`), `CartItem` snapshot shape, `AdminMetrics` shape, flat
50/600 EGP shipping, no tax, `paymentMethod:'cash_on_delivery'`, client-side cart in localStorage.

---

## 4. Solution structure

```
backend/
  LumaBeauty.sln
  Directory.Build.props            # net10.0, nullable enable, warnings-as-errors, TreatWarningsAsErrors
  Directory.Packages.props         # central package versions (EF Core 10.0.x, Identity, FluentValidation)
  src/
    LumaBeauty.Domain/             # no package refs beyond BCL
      Catalog/        Product, ProductVariant, Category, Brand, ProductImage, ProductStatus
      Orders/         Order, OrderItem, OrderStatusHistoryEntry, FulfillmentStatus, PaymentStatus
      Promotions/     DiscountCode, DiscountRedemption, PromotionalBanner, DiscountType
      Customers/      CustomerAddress, WishlistItem
      Inventory/      InventoryAdjustment, InventoryAdjustmentReason
      Checkout/       CheckoutIdempotencyRecord
      Common/         LocalizedText (VO), Money/Currency, ShippingAddress (VO), DomainError, Entity base
    LumaBeauty.Application/        # → Domain only
      Abstractions/   IUnitOfWork, IProductRepository, IOrderRepository, IDiscountRepository,
                      ICustomerRepository, IIdempotencyStore, IFileStorage, IStoredFileRepository, IClock, ICurrentUser,
                      IProductReadQueries, IOrderReadQueries, IAdminMetricsQueries
      UseCases/       <Aggregate>/{Queries,Commands}/<Name>/<Name>Query.cs|Command.cs  (record + handler per file),
                      <Aggregate>/Common/ (rules), <Aggregate>/Validators/  — Auth, Products, Brands, Categories, Banners,
                      Discounts, Files, Stock, Competitors, Customers, Addresses, Wishlist, Checkout, Orders,
                      OrderEntry, Reports, Dashboard
      Administration/ Auth/ Checkout/ Orders/ …   public DTOs and ports (…Contracts.cs), no use cases
      Common/         Result<T>, ErrorCodes, PricingService (port of shopLogic), AddressValidator
    LumaBeauty.Infrastructure/     # → Application, Domain
      Persistence/    ApplicationDbContext, UnitOfWork, Configurations/*, Interceptors/, Migrations/
      Repositories/   ProductRepository, OrderRepository, DiscountRepository, CustomerRepository, IdempotencyStore
      ReadQueries/    ProductReadQueries, OrderReadQueries, AdminMetricsQueries   (no-tracking + projections)
      Identity/       ApplicationUser, IdentitySeeder, AdminProvisioner
      Storage/        FileStorageOptions (the FileStorage settings), LocalFileStorage
      Seed/           DevDataSeeder  (ports server/seedData.ts)
    LumaBeauty.Api/                # → Application, Infrastructure
      Controllers/    JSON API: Auth, Catalog, Checkout, Customer, Files, AdminApi (one IMediator each)
      Areas/Admin/    server-rendered administration pages (/admin)
      Common/         ApiControllerBase, ApiResults (RFC 7807), GlobalExceptionHandler
      Middleware/     ProblemDetailsExceptionHandler, TraceIdEnricher
      Configuration/  CookieAuth, Cors, RateLimiting, HealthChecks, OpenApi
      wwwroot/        published SPA (prod)
  tests/
    LumaBeauty.UnitTests/          # pricing, transitions, validators, architecture boundaries
    LumaBeauty.IntegrationTests/   # WebApplicationFactory + real SQL Server
```

**Boundary enforcement is tested, not just documented**: a `ArchitectureTests` fixture asserts
`LumaBeauty.Domain` references no `Microsoft.EntityFrameworkCore*`/`Microsoft.AspNetCore*`/`Identity`
assembly, and `LumaBeauty.Application` references no `LumaBeauty.Infrastructure`.

---

## 5. Repository + Unit of Work — and exactly how checkout uses them

### Interfaces (Application)

```csharp
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken ct = default);
    Task<T> ExecuteInTransactionAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct = default);
}

public interface IProductRepository          // aggregate persistence, task-shaped
{
    Task<Product?> GetWithVariantsAsync(string productId, CancellationToken ct);
    Task<IReadOnlyList<Product>> GetForCheckoutAsync(IReadOnlyCollection<string> productIds, CancellationToken ct);
    Task<int> TryDeductStockAsync(string variantId, int quantity, CancellationToken ct); // conditional UPDATE, rows affected
    void Add(Product product);
}
```

No generic `IRepository<T>`, no `IQueryable`/`DbSet` leaks. Listing, dashboards and reporting go through
**separate read-query interfaces** implemented in Infrastructure with `AsNoTracking()` + `Select`
projections and SQL-side paging.

`UnitOfWork` wraps the **same scoped `ApplicationDbContext`** injected into every repository, so all
participants share one change tracker. Repositories **never** call `SaveChangesAsync`.
`ExecuteInTransactionAsync` runs through `Database.CreateExecutionStrategy()` so it is correct under the
SQL Server **retrying** execution strategy (the classic "transaction + retry" trap).

### `PlaceOrderCommandHandler` — the commit boundary

```
ExecuteInTransactionAsync:
  1. IIdempotencyStore.TryBeginAsync(scope, key, fingerprint)
       → Existing(sameFingerprint)  ⇒ return original order, 200, no side-effects
       → Conflict(differentPayload) ⇒ Result.Conflict(ErrorCodes.IdempotencyKeyReuse)  → 409
  2. Validate address (ported rules) → Result.Invalid(field errors) → 400
  3. ProductRepository.GetForCheckoutAsync(ids) — authoritative names, SKUs, shades, sizes, PRICES
       (client-sent prices/totals are discarded entirely)
  4. PricingService.Calculate(lines, coupon) — ported shopLogic, decimal, 2-dp away-from-zero
  5. foreach line: TryDeductStockAsync(variantId, qty)
         UPDATE ProductVariants SET Stock = Stock - @q
         WHERE Id = @id AND Stock >= @q AND IsActive = 1
       rows = 0 ⇒ Result.Conflict(ErrorCodes.InsufficientStock, variantId) → 409, transaction rolls back
  6. DiscountRepository.TryRedeemAsync(code) — conditional increment guarded by UsageLimit + rowversion
  7. OrderRepository.Add(order with full snapshot, Pending/Unpaid, guestAccessTokenHash)
  8. InventoryAdjustment rows (reason = OrderPlaced)
  9. IdempotencyStore.Complete(key, orderId)
 10. uow.SaveChangesAsync()        ← single logical commit
```

Stock, order, redemption and idempotency record commit **together or not at all**. Step 5's conditional
`UPDATE … WHERE Stock >= @q` is what makes "two customers, one last unit" impossible — the second
statement affects 0 rows and the whole transaction unwinds.

Cancellation mirrors it: `CancelOrderCommandHandler` checks `Order.StockRestored` **inside** the
transaction and flips it in the same save, so restoration happens exactly once even under concurrent
cancel attempts (`rowversion` on `Order` rejects the loser).

---

## 6. Persistence specifics

- Database `LumaBeauty` created with `COLLATE Arabic_100_CI_AI`; all text `NVARCHAR`. `LocalizedText`
  mapped as an **owned type** → `NameEn`/`NameAr` columns (matches `{en,ar}` JSON exactly, stays indexable).
- File records live in their own schema: `document.Files` (everything else is `dbo`). The files themselves are on disk
  under `FileStorage:RootPath` (`images`, `documents`); a row holds a kind and a generated name, never a path.
- Money: `decimal(18,2)`; rounding helper `Round2(x) = Math.Round(x, 2, MidpointRounding.AwayFromZero)`
  to match JS `Math.round(x*100)/100` for non-negative amounts. `Currency` stored as `char(3)` default `EGP`.
- Timestamps: `datetime2(3)` UTC only, written through an `IClock` + a SaveChanges interceptor.
- Keys stay **human-readable strings** (`nvarchar(64)`) to preserve the frontend contract and the seed
  data; new orders take `LUM-` + a SQL `SEQUENCE` (replaces `Math.random()` collisions).
- Constraints: `UQ ProductVariants.Sku`, `UQ Orders.OrderNumber`, `UQ CheckoutIdempotency(Scope,Key)`,
  `UQ DiscountRedemptions(Code,OrderId)`, `UQ WishlistItems(UserId,ProductId)`,
  `CK ProductVariants.Stock >= 0`, `CK OrderItems.Quantity > 0`, `CK Prices >= 0`,
  `CK DiscountCodes.CurrentUsage <= UsageLimit OR UsageLimit = 0`.
- Indexes: `Products(Status, CategoryId)`, `Products(BrandId)`, `Products(CreatedAtUtc DESC)`,
  `ProductVariants(ProductId)`, `Orders(CustomerId, CreatedAtUtc DESC)`, `Orders(FulfillmentStatus)`.
- `rowversion` on `ProductVariant`, `Order`, `DiscountCode`.
- **Brand trap handled**: `Brand` and `Category` carry a minted key (`brand-…`, `cat-…`) plus the readable
  `Slug` the storefront links with; `Product.BrandId`/`CategoryId` are FKs to the keys, while the DTO still
  emits `brand: "<name>"` and `category: "<slug>"` so the existing UI keeps working.
- Migrations: `InitialCreate` (incl. Identity tables) → `dotnet ef migrations script --idempotent`
  produces `backend/db/LumaBeauty.sql` for SSMS review.
- Dev seed: `DevDataSeeder` ports all 22 products / 41 variants / 5 categories / 6 brands / 3 coupons /
  2 banners from `server/seedData.ts`, preserving IDs so existing hardcoded references
  (`WishlistContext` seed `prod-1/7/14`, `HomePage` `WELCOME15`/`LUMA50`) keep resolving.

---

## 7. Auth & hosting decision

**Chosen: ASP.NET Core Identity + HttpOnly cookie, same-origin.** The spec prefers it and the app can
achieve same-origin in both modes:

- **Dev**: `vite.config.ts` gains `server.proxy['/api'] → https://localhost:7051` (`secure:false`,
  `changeOrigin:true`). Browser sees one origin (`localhost:5173`) → cookie is first-party, no CORS.
- **Prod**: `dotnet publish` + the Vite `dist/` copied to `LumaBeauty.Api/wwwroot`; API serves the SPA
  with a fallback route → literally one origin.

Cookie: `HttpOnly`, `Secure`, `SameSite=Lax`, sliding 7-day expiry (matches today's 7-day session).
**CSRF**: antiforgery token issued at `GET /api/v1/auth/csrf`, echoed by the client in `X-XSRF-TOKEN` on
every unsafe cookie-authenticated request. API returns **401/403 as JSON Problem Details**, never a login
redirect. Data-protection keys persisted to disk/registry for IIS so cookies survive app-pool recycles.
If a split-origin deployment is later required, the fallback is a bearer JWT — the centralized client
isolates that choice to one file.

Guest checkout is preserved: placement returns a one-time high-entropy `guestAccessToken` (only its hash
is stored, never logged); `GET /orders/{id}` accepts owner session **or** that token; 30-day expiry,
revoked when the order reaches a terminal state.

Rate limits: fixed-window on `/auth/*` (10/min/IP) and `/orders` (5/min/identity); Identity lockout after
5 failures / 15 min. First admin provisioned from configuration (`AdminSetup:Email` + user-secret
password), never a committed credential.

---

## 8. Staged execution plan

| Stage | Deliverable | Done when |
|---|---|---|
| **1 — Skeleton** | 6 projects, solution, central packages, DI composition, Problem Details, OpenAPI, health checks, architecture boundary tests | `dotnet build` clean; `/health/live` + `/swagger` respond; boundary tests green |
| **2 — Persistence** | Entities, Fluent configs, `ApplicationDbContext`, repositories, read queries, `UnitOfWork`, `InitialCreate` migration, idempotent SQL script, dev seeder | `dotnet ef database update` creates `LumaBeauty` on `localhost`; seeded counts match db.json (22/41/5/6/3/2) |
| **3 — Auth** | Identity, cookie + CSRF, lockout, rate limits, admin provisioning, `/auth/*`, ownership policies | Register→login→me→logout round-trips via `curl -c/-b`; admin endpoints 403 for customers |
| **4 — Catalog & admin** | Products/categories/brands/banners read + admin CRUD, inventory adjust, image upload, metrics | Storefront boot endpoints return seeded data in the exact legacy envelopes |
| **5 — Checkout core** | `PricingService`, `PlaceOrder`, idempotency, stock conflicts, coupons, status machine, cancel, payment collection | Unit + integration suites green, incl. concurrency and duplicate-checkout tests |
| **6 — Customer features** | Orders history, addresses, wishlist, guest order access | Ownership tests green |
| **7 — Frontend integration** | `src/api/` typed client (NSwag-generated types + hand-written client), contexts rewired, Vite proxy, npm scripts, Arabic + English walkthrough | `npm run lint` (tsc) + `npm run build` clean; browser verification of both languages |

Retirement of the mock layer happens at the end of Stage 7: `server.ts`, `server/db.ts`,
`server/seedData.ts`, `data/db.json` and the `express`/`tsx`/`dotenv` deps are removed once the SQL seed
reproduces their data — a clean cutover with no dual sources of truth.

---

## 9. Test matrix (spec §13)

| Requirement | Project | Technique |
|---|---|---|
| Price / discount / delivery / total math | Unit | Port of the 8 `shopLogic.test.ts` cases + cap/expiry/limit edges |
| Valid & invalid order transitions | Unit | Table-driven over the full status matrix |
| Product-variant selection & archived/inactive exclusion | Unit + Integration | Handler tests |
| Ownership & admin authorization | Integration | Customer A cannot read B's order/addresses; customer hitting `/admin/*` → 403 |
| Duplicate checkout | Integration | Same key twice → one order, 200 + `isDuplicate`; same key different payload → 409 |
| Concurrent last unit | Integration | Two parallel `POST /orders` on stock = 1 → exactly one 201, one 409, final stock 0 |
| Coupon usage limits under concurrency | Integration | N parallel redemptions on `usageLimit = 1` |
| Cancellation restores stock exactly once | Integration | Double-cancel race → stock restored once, `StockRestored` true |
| Transaction rollback on failure | Integration | Force failure after deduction → stock, coupon usage and idempotency record all unchanged |
| Historical order immutability | Integration | Edit product name/price after order → order snapshot unchanged |

Integration tests run against a **real, isolated SQL Server database** (`LumaBeauty_Test_<guid>` on
`localhost`, dropped after the run) via `WebApplicationFactory` — in-memory providers cannot evidence
`rowversion`, check constraints or transaction semantics, so they are not used for those cases.

---

## 10. Decisions taken (documented, not asked)

1. **Cookie auth over bearer tokens** — same-origin is achievable in dev and prod; removes the
   XSS-exfiltratable `localStorage['luma_token']`.
2. **String PKs retained** (`prod-1`, `var-1-2`) — preserves the frontend contract and all seed/demo
   references; `nvarchar(64)` with a unique `Sku` carrying the real business identity.
3. **`{en,ar}` kept as owned columns**, not a translation table — matches the frontend's `l()` helper
   exactly and avoids a join on every catalog read.
4. **No tax engine** — the frontend has no tax concept; a configurable `TaxRate` of `0` is wired into
   `PricingService` so it can be enabled without a schema change.
5. **No server cart tables** — the frontend cart is localStorage-only and checkout revalidates every
   line; signed-in cart sync is out of scope until the UI needs it.
6. **Cancel is terminal** — the mock's un-cancel/re-deduct path is dropped as unsafe.
7. **Client-side shop filtering retained** for UX (instant response); server-side filter/sort/paging is
   implemented and available for the next iteration.
8. **Delivery fee stays pre-discount and flat** (600/50) — matching current behaviour exactly; thresholds
   move to configuration.

## 11. External configuration still required at deploy time

| Setting | Purpose | Default / note |
|---|---|---|
| `ConnectionStrings:Default` | SQL Server | dev: `Server=localhost;Database=LumaBeauty;Trusted_Connection=True;TrustServerCertificate=True` |
| `AdminSetup:Email` / `AdminSetup:Password` | first admin | user-secrets / env var only |
| `Cors:AllowedOrigins` | only if split-origin | empty in same-origin deployments |
| `FileStorage:RootPath` (+ `ImagesFolder`, `DocumentsFolder`, `PublicBasePath`) | where uploaded images and documents live — the one place to move them | required in prod, absolute, outside the app folder; dev: `D:\Programming\luma-beauty`; images `images`, documents `documents`, public path `/media`; limits are code (5 MB images, 8 MB documents) |
| `Jwt:SigningKey` | signs sign-in JWTs, anti-forgery and reset tokens | required in prod |
| `Pricing:FreeShippingThreshold` / `Pricing:StandardShippingFee` / `Pricing:TaxRate` | money rules | 600 / 50 / 0 |

No e-mail or payment provider is wired: the frontend has no such flow (newsletter form is local-only,
COD is the single payment method), so no credentials are needed.
