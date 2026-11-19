# LumaBeauty Backend Implementation Plan

> **For agentic workers:** Implement this plan task by task. If available, use `superpowers:executing-plans` or `superpowers:subagent-driven-development`. Otherwise follow the same dependency, verification, and handoff rules below. All implementation tasks are initially **not started**.

**Goal:** Replace the prototype Express/JSON backend with a working ASP.NET Core and SQL Server backend, integrate the existing React storefront and admin screens, and preserve their intended shopping behavior.

**Architecture:** One deployable API with Domain, Application, Infrastructure, and API projects. Use focused repositories for writes, separate DTO-oriented read queries, and a thin Unit of Work. Database mutations belonging to one business operation share a context and transaction within each execution attempt.

**Tech stack:** ASP.NET Core 10, EF Core 10, SQL Server 2022 or the confirmed supported deployment instance, ASP.NET Core Identity, existing React/TypeScript/Vite frontend, xUnit, and an isolated SQL Server integration-test database.

**Spec:** The user-supplied `PLAN.md`, supplemented by the corrections and task requirements in this document. Keep both files available to the executing agent.

**Review date:** 31 October 2026, Africa/Cairo.

**Evidence boundary:** The supplied plan was reviewed in full. Its descriptions of source files, installed software, and existing data are reported findings, not independently reproduced observations. Only the plan was supplied for this review. Phase 0 verifies those claims in the actual repository and environment. Paths below for new files are proposed; resolve existing frontend filenames against the real repository before editing.

## 1. Assessment and scope

The architecture is appropriate for this application. Retain the four application layers, EF Core, SQL Server, specific repositories, Identity cookies, historical order snapshots, variant-level inventory, and real database tests. The original document is a good design baseline, but its seven broad stages leave several failure paths and integration details unspecified.

The supplied plan describes a storefront that already talks to an Express API backed by `data/db.json`. It reports 22 products, 41 variants, three orders, two users, three coupons, two banners, five categories, and six brands. The work is therefore a backend replacement and integration project. Treat the reported order and user records as data to classify and preserve until proven disposable.

The main deliverables are a .NET backend, a SQL Server schema and deployment scripts, functioning account security, catalog/admin/customer endpoints, correct checkout and stock accounting, and a React client connected to those endpoints. Missing UI actions must be completed or explicitly deferred; an endpoint alone does not finish a user feature.

## 2. Corrections to adopt before implementation

### R01. Make transaction failure behavior explicit

Original reference: `PLAN.md` section 5.

`ExecuteInTransactionAsync<T>` must not commit merely because its delegate returned normally. A returned failed application `Result` must cause rollback. `SaveChangesAsync` is not the final commit of an already-open explicit transaction. Immediate stock/coupon updates must be enclosed from the first mutation through the explicit commit. EF direct updates also bypass the change tracker and its automatic concurrency handling. [S1, S2]

Choose a Result-aware transaction boundary or translate an internal abort exception outside it. Read checkout snapshots without tracking; do not later save stale variant or coupon entities. Direct updates must include their own guards, affected-row checks, timestamps, and audit writes.

### R02. Specify replay-safe retries and idempotency coordination

Original reference: sections 3, 5, and 6.

Freeze a concrete SQL coordination algorithm for `(scope, key)` before building checkout. Reserve or serialize the key before changing inventory; a unique index checked only at the final save is insufficient as the complete algorithm. Compute the request fingerprint on the server from canonical validated inputs.

Use a fresh context/dependency scope for a replayed whole-operation attempt, with repositories sharing that attempt's context. A lost acknowledgement during commit can leave the outcome unknown; consult durable completed idempotency state before trying to create another order. [S3]

Use bounded waits and retries, deterministic variant ordering, customer/guest scope isolation, and a documented retention policy. A changed payload with the same key returns 409. A committed attempt is replayed before checking whether its old quote or coupon has since expired.

### R03. Make guest checkout recoverable

Original reference: contract C7 and section 7.

The plan's hash-only guest token, returned once, cannot be recovered from that hash if the first response is lost. Establish a stable, unguessable guest-session credential before submission. Preserve an encrypted replay response or implement equivalent scoped recovery so the same browser can recover its completed order. An idempotency key alone is not authorization.

Recommended default: retain read-only guest access for the stated 30-day period even after delivery or cancellation; allow explicit revocation. Keep credentials out of URLs and logs. Persist enough client state to recover the checkout attempt, order ID, and confirmation view on reload. Record what happens when cookies/storage are lost; cross-device account recovery is a separate feature.

### R04. Use server-driven catalog filtering and paging together

Original reference: contract C12 and decision 7.

Do not filter only the first page as if it were the entire catalog. Wire search, filters, sorting, and pagination into the API request in the first integrated version. Keep the visual controls. Reset the page when filters change and cancel or ignore stale search responses.

Homepage collections, wishlist resolution, product modals, admin inventory, and other catalog consumers must also fetch their actual data rather than assume the initial page contains every product. Test with more products than one page can hold.

### R05. Make the displayed checkout quote authoritative

Original reference: `POST /discounts/validate` and checkout pricing steps.

Replace the trusted client-subtotal preview with a quote use case accepting variant IDs, positive integer quantities, coupon, and relevant delivery inputs. Return server-computed line prices, discount, shipping, and total. A signed/otherwise protected quote token can bind the displayed calculation and expiry to the eventual placement request.

Recalculate at placement. If relevant values changed, return a new quote and require the customer to accept it; never silently confirm a different amount. Quotes do not reserve stock. Decide rounding from decimal business rules and test midpoint cases; do not promise universal bit-for-bit equivalence to JavaScript floating-point calculations.

### R06. Integrate browser authentication early

Original reference: section 7 and stages 3/7.

Switch explicitly from the Express-hosted development command to the chosen Vite development command. Configure the `/api` proxy, ports, and browser-facing HTTPS behavior together. Confirm cookies and CSRF in a real browser. Merely adding a Vite proxy setting does not change which server `npm run dev` starts. [S4]

Implement CSRF bootstrap and validation, including the intended login/logout behavior, and obtain a fresh token after authentication changes. Same-origin hosting does not eliminate CSRF. A future split-origin deployment requires an authentication design review; switching to JWT is not a one-file substitution. [S5]

### R07. Complete API contracts and missing UI ownership

Original reference: section 2 and the frontend feature-status table.

Add contract fixtures for casing, nullability, decimal JSON values, timestamps, status enums, errors, and paging. Add explicit list endpoints for addresses and wishlist, an authenticated admin catalog endpoint, and the reference-data management operations actually required by the UI.

Prefer idempotent wishlist add/remove endpoints to a retry-sensitive toggle. Remove hardcoded favorites from normal account initialization, hydrate from the server, and clear account state on logout/account changes. Specify guest-to-account merge behavior.

Name the owner task for variant editing, image upload, banner editing, cancellation, COD collection, and confirmation recovery. Record profile editing, password recovery, and failed/refused-delivery handling as implemented or explicitly deferred; do not present unfinished controls as working.

### R08. Preserve prototype data during cutover

Original reference: section 0's greenfield statement and stage 7 retirement.

No existing SQL database does not mean no existing data. Back up and classify `data/db.json`, including users/orders and changes made through the prototype admin. Do not substitute stale seed data for edited current records.

Keep legacy code/data recoverable until reconciliation passes. Existing users without password hashes need a controlled account setup/reset decision if they are real users; do not recreate passwordless login or assign a shared default password. Protect unrelated databases and restrict test cleanup to the exact database created for that run.

### R09. Separate language storage from comparison rules

Original reference: sections 0 and 6.

`nvarchar` stores Arabic text; selecting an Arabic collation is a separate comparison/sorting decision. Verify the full actual collation name. Choose and test linguistic behavior for names and explicit binary/ordinal or normalized behavior for machine keys. An accent/case-insensitive database default must not accidentally merge distinct idempotency keys. [S6]

### R10. Finish business-policy and release details

Original reference: sections 6, 8, 10, and 11.

Reject invalid quantities rather than silently clamp them. Define whether cancellation restores coupon usage; proposed MVP default is no restoration, with lifetime usage documented. Preserve redeemed coupons through archival. Define COD collection eligibility and protect collection/cancellation races.

Keep the MVP's existing no-tax calculation. Do not expose a dormant `TaxRate` setting that can change totals without tax fields and UI support. Reconcile the reported governorate list with the actual intended delivery coverage.

Provision the database separately from applying its migration script, and specify the script output path. [S7] SQL Server Developer Edition is suitable for development/testing; production needs an appropriate production offering. [S8] Package IIS configuration, runtime identity access, data-protection keys, uploads, backup/restore, and staging verification as an explicit final phase.

## 3. Global constraints

- Preserve the existing visual design, Arabic/English localization, and intended customer workflows.
- Keep `{ en, ar }` localized values and legacy response envelopes where practical; document deliberate changes.
- Preserve string IDs in the API. Distinguish the internal order ID from display `OrderNumber` such as `LUM-######`; do not truncate an order sequence when it exceeds six digits.
- Prices and stock belong to purchasable variants. Products without selectable options have one default variant.
- Use server-authoritative decimal EGP calculations. Preserve free shipping at a pre-discount subtotal of **600 EGP**, the standard **50 EGP** fee below it, zero fee on an empty quote, and low-stock classification **0 < stock <= 5**.
- Preserve address rules after verifying the actual source: name length >= 3, governorate/city >= 2, street address >= 5, and the existing normalized Egyptian-mobile validation behavior. Report exact field errors and localizable error codes.
- Keep the browser-persisted cart for this release. Adding to cart does not reserve inventory.
- Cash on delivery is the implemented payment method. Fulfillment and collection are separate state changes.
- Domain has no EF/ASP.NET/Identity dependency. Application has no Infrastructure dependency and exposes no `IQueryable`/`DbSet`.
- Repositories do not save independently. Use one scoped context per transaction attempt; retries get clean attempt state.
- Use explicit DTOs, async I/O, cancellation tokens, bounded paging, and server-side authorization/ownership checks.
- Preserve historical order snapshots and audit records. Prefer archival to destructive deletion of referenced business records.
- Use supported stable package versions confirmed on the target machine; do not silently retarget the project.
- Existing uploaded plan claims must be verified before they become implementation assumptions.
- Production rollout is a separate action; this runbook first produces tested code and reviewable deployment artifacts.

## 4. Review focus

| Failure condition | Required behavior | Primary task |
|---|---|---|
| A second cart line fails after the first stock update | No partial stock, coupon, order, or idempotency changes | P5.3 |
| The order commits but the browser loses the response | Same scoped attempt recovers one order and guest access | P5.2, P5.4 |
| A matching product exists beyond the first page | Search/filter/sort covers the complete result set | P4.1 |
| User A logs out and user B logs in in the same tab | No stale auth, CSRF, wishlist, address, or order data leaks | P3.2, P3.3 |
| Checkout, cancellation, and stock administration race | Correct quantities, audited changes, no duplicate restoration | P4.2, P6.1, P7.1 |

## 5. Phase map

| Phase | Tasks | Outcome | Exit gate |
|---|---|---|---|
| 0 — Baseline and decisions | P0.1–P0.3 | Verified assumptions, corrected contracts, and agreed feature scope | Inputs and decisions recorded; data recoverable |
| 1 — Foundation and early connection | P1.1–P1.3 | Buildable layers, React-to-API connection, business rules | Build and focused rule tests pass |
| 2 — SQL Server persistence | P2.1–P2.2 | Schema, repositories, transaction infrastructure, test DB | Fresh/repeated migration and persistence tests pass |
| 3 — Accounts and ownership | P3.1–P3.3 | Real login, browser CSRF, customer-owned data | Browser auth/ownership scenarios pass |
| 4 — Catalog and store administration | P4.1–P4.3 | Correct paged browsing and editable merchandise/content | Public and admin flows work through SQL Server |
| 5 — Checkout | P5.1–P5.4 | Quotes, recoverable idempotency, atomic orders, confirmation | Checkout fault, concurrency, and reload tests pass |
| 6 — Fulfillment and customer history | P6.1–P6.3 | Cancellation, COD collection, account/admin order views | Lifecycle and ownership tests pass |
| 7 — Full integration and cutover | P7.1–P7.3 | Bilingual integrated app using one authoritative backend | Data reconciliation and end-to-end flows pass |
| 8 — Release preparation | P8.1–P8.2 | Deployable package and operational instructions | Staging smoke/recovery evidence recorded |

## 6. File and interface conventions

Use the original plan's six projects under `backend/src` and `backend/tests`. Proposed shared files include:

| Location | Responsibility |
|---|---|
| `docs/backend/DECISIONS.md` | Corrected assumptions, policy choices, and deferred scope |
| `docs/backend/API_CONTRACTS.md` and `docs/backend/contracts/` | Endpoint matrix and representative JSON fixtures |
| `docs/backend/AGENT_PROGRESS.md` | Current task, actual verification, blockers, next task |
| `backend/src/LumaBeauty.Application/Common/Result.cs` | Application results independent of HTTP |
| `backend/src/LumaBeauty.Application/Abstractions/IUnitOfWork.cs` | Small save/transaction contract |
| `backend/src/LumaBeauty.Infrastructure/Persistence/CheckoutTransactionRunner.cs` | Fresh attempt scope, explicit commit/rollback, retry verification |
| `backend/src/LumaBeauty.Application/Checkout/` | Quote/place-order contracts and orchestration |
| `backend/src/LumaBeauty.Infrastructure/Checkout/` | Durable idempotency coordination and protected replay data |
| `src/api/httpClient.ts` and feature API modules | Typed frontend transport and error mapping |
| `tests/e2e/` | Browser flow checks where browser-test tooling is available |
| `backend/db/` | Provisioning guidance and generated migration script |

Freeze the following interfaces in P0.2/P2.3, then change them only with all dependent callers:

- `IUnitOfWork.SaveChangesAsync(CancellationToken) -> Task<int>`.
- A Result-aware transaction operation returning `Task<Result<T>>`, with failure rollback. Prefer a dedicated checkout runner if a generic Unit of Work would otherwise grow a service-locator-style API.
- `IProductReadQueries.SearchAsync(ProductSearchRequest, CancellationToken) -> Task<PagedProductsDto>`.
- `QuoteCheckoutRequest` contains variant IDs, quantities, coupon, and delivery inputs; `CheckoutQuoteDto` contains canonical lines/totals and `quoteToken`.
- `PlaceOrderRequest` contains the chosen items, address, optional coupon/contact, and accepted quote token; the idempotency key remains a request header.
- `PlaceOrderResponse` retains the order envelope and includes the replay indicator plus the documented guest access mechanism.
- Repository and idempotency outcomes have explicit types for acquired, replay, payload conflict, and retryable in-progress; HTTP mapping stays in API.

Do not paste hypothetical source line numbers into edit commands. The original plan's line references can become stale.

## 7. Task execution rules

1. Read the current task, its prerequisites, relevant decisions, and the actual files it touches. After Phase 0, avoid repeating a full repository scan for each task.
2. For business behavior, add the smallest useful failing test, observe the intended failure, implement, and rerun it. For documentation/scaffolding, use direct inspection/build checks rather than artificial tests.
3. Change only the task's feature and necessary shared interfaces. Update dependent consumers when an agreed contract changes.
4. Verify the task's acceptance criteria. Run focused tests during the task; run the broader relevant suite at a phase gate.
5. Record changed files, commands, actual outcomes, unresolved risks, and the next task in `AGENT_PROGRESS.md`. Mark a task complete only with evidence.
6. A build that could not run is **blocked**, not passed. A SQL Server test is not replaced with an in-memory test and described as equivalent.
7. Keep unrelated user changes. Use the repository's established branching/commit workflow; never commit credentials or customer-data backups.
8. Within an authorized phase, proceed through ready tasks. A failed prerequisite blocks its dependents, but does not require abandoning independent work.

## Phase 0 — Baseline and decisions

### P0.1 — Verify the repository, environment, and data baseline

**Depends on:** None.

**Files:** Read `PLAN.md`, `package.json`, `server.ts`, `server/db.ts`, `server/seedData.ts`, `data/db.json`, `src/types/index.ts`, and `vite.config.ts`; create `docs/backend/BASELINE.md` and `AGENT_PROGRESS.md`.

**Produces:** Actual command results, current data counts, baseline commit/state, and backup manifest.

- [ ] Check git status, SDK/tool versions, SQL connectivity, full database collation, and existing scripts without exposing credentials.
- [ ] Run the existing frontend type/build checks and identify how its current tests execute.
- [ ] Back up the JSON data outside tracked source; classify records as demo or operational, preserving ambiguous records.
- [ ] Record differences from the uploaded plan, including current product/variant counts and real user/order handling.

**Done when:** The environment and existing behavior are reproducible, baseline failures are explicit, backups are recoverable, and no unrelated database has been changed.

### P0.2 — Freeze corrected contracts and critical behavior

**Depends on:** P0.1.

**Files:** Create `docs/backend/DECISIONS.md`, `API_CONTRACTS.md`, and representative fixtures in `docs/backend/contracts/`.

**Produces:** Contracts consumed by all API, database, and frontend tasks.

- [ ] Adopt R01–R10 and map each to its owning task. Record any actual project constraint requiring a different choice.
- [ ] Specify server catalog paging, quotes, registration/login/me/CSRF, address/wishlist reads, admin catalog reads, and order recovery contracts.
- [ ] Define canonical idempotency inputs/scope, quote-change behavior, guest-read retention, coupon cancellation accounting, payment eligibility, and inventory adjustment conflicts.
- [ ] Define casing, nulls, dates, money, IDs versus order numbers, error shapes, paging defaults/limits, and legal statuses with example JSON.

**Done when:** Every existing API consumer maps to a contract; critical checkout outcomes and shared types have one unambiguous definition.

### P0.3 — Assign UI scope and acceptance fixtures

**Depends on:** P0.2.

**Files:** Create `docs/backend/ACCEPTANCE.md`; read `src/utils/shopLogic.test.ts`, contexts, and page components.

**Produces:** Screen-to-task coverage and named acceptance scenarios.

- [ ] Assign cancellation, COD collection, variant editing, upload, banner editing, and confirmation recovery to tasks below.
- [ ] Explicitly include or defer profile editing, password recovery, category/brand management UI, and failed/refused-delivery handling.
- [ ] Capture current eight pricing tests plus valid/invalid addresses and Arabic fixtures; add a catalog fixture exceeding three pages.
- [ ] Define changed-price acceptance, lost-response recovery, account switching, and isolated database cleanup scenarios.

**Done when:** Each promised feature has a UI action and a test; deferred behavior has no fake-success control.

## Phase 1 — Foundation and early connection

### P1.1 — Create the solution and API foundation

**Depends on:** P0.2.

**Files:** Create the six projects from `PLAN.md`, `Directory.Build.props`, `Directory.Packages.props`, API `Program.cs`, common results/errors, and architecture tests.

**Produces:** Buildable dependencies, DI entry points, Problem Details mapping, OpenAPI, and liveness endpoint.

- [ ] Scaffold the solution with verified .NET/package versions and enforce the stated project references.
- [ ] Add Result/error contracts, exception handling, trace identifiers, cancellation propagation, and thin endpoint conventions.
- [ ] Add `/health/live` and OpenAPI; introduce database readiness only once its real check exists.
- [ ] Build and verify dependency-boundary tests and a representative validation/error response.

**Done when:** `dotnet build backend/LumaBeauty.sln` passes, forbidden dependencies are absent, and API errors contain no internal exception details.

### P1.2 — Connect the existing React app to the API early

**Depends on:** P1.1.

**Files:** Create `src/api/httpClient.ts`, `src/api/errors.ts`; modify `vite.config.ts`, `package.json`, and environment examples.

**Consumes:** P0.2 error contracts. **Produces:** Central API base path, credentials handling, proxy, and explicit old/new development commands.

- [ ] Provide a direct Vite development command and explicit `/api` proxy/ports; retain the legacy path only as a recoverable development option.
- [ ] Implement typed JSON/error handling, cancellation, and hooks for CSRF and idempotency headers.
- [ ] Verify a browser request reaches .NET and an API 404 remains JSON instead of the SPA index page.
- [ ] Run existing frontend checks; record the actual local browser/API URLs and certificate setup.

**Done when:** React-to-.NET requests work through the chosen dev topology before business APIs are complete. No fallback silently writes to the mock backend.

### P1.3 — Implement deterministic business rules

**Depends on:** P0.3, P1.1.

**Files:** Create Domain order/value-object types, Application pricing/address rules, and `PricingTests`, `AddressValidationTests`, `OrderTransitionTests`.

**Produces:** Pure calculations, input invariants, and the baseline state-transition policy.

- [ ] Port verified pricing cases: 599 subtotal gives 50 shipping; 600 gives 0; discount does not move the free-shipping threshold.
- [ ] Add fixed/percentage caps, midpoint decimal rounding, coupon expiry boundaries, and strictly positive integer order quantities.
- [ ] Add address/phone fixtures and original error-message compatibility with stable error codes.
- [ ] Pin legal fulfillment transitions and keep payment collection separate.

**Done when:** Focused unit tests pass without a database and preserve agreed decimal business results; invalid inputs are rejected.

## Phase 2 — SQL Server persistence

### P2.1 — Map entities, constraints, and historical data

**Depends on:** P1.1, P1.3.

**Files:** Domain feature entities; Infrastructure `Persistence/ApplicationDbContext.cs` and `Configurations/`.

**Produces:** Explicit schema and model snapshot ready for migrations.

- [ ] Map products/variants, normalized brand/category references, localized names, orders/snapshots, addresses, wishlist, coupons/redemptions, and audits.
- [ ] Configure decimal precision, UTC timestamps, string ID lengths, unique SKUs/order numbers, foreign-key behavior, and nonnegative/quantity constraints.
- [ ] Map Identity in Infrastructure and concurrency tokens where used; define machine-key comparison independently of linguistic names.
- [ ] Map idempotency, guest-session/access, and protected replay fields from the frozen contracts; preserve referenced orders/coupons on archival.

**Done when:** Model validation and build checks pass; mappings state the required relationships, deletion behavior, precision, and key semantics. P2.2 owns the actual SQL round-trip and constraint verification.

### P2.2 — Deliver migrations, controlled seed data, and SQL test isolation

**Depends on:** P2.1.

**Files:** Infrastructure `Migrations/`, `Seed/DevDataSeeder.cs`; `backend/db/`; IntegrationTests `SqlServerFixture.cs`.

**Produces:** Reproducible database setup and a real isolated database test harness.

- [ ] Document database provisioning with the chosen collation and generate `InitialCreate`, including Identity.
- [ ] Generate the idempotent script with explicit project/startup/output options; test applying it twice to a newly provisioned database.
- [ ] Seed verified development catalog data idempotently; import real records only through the P0.1 mapping and controlled migration process.
- [ ] Create a unique test database per run; guard creation/drop by exact recorded identity and configured test server, never a wildcard or application connection.

**Done when:** A fresh SQL database is reproducible, repeated setup is safe, seed counts match the chosen source, Arabic/precision/constraint checks pass on SQL Server, and database tests cannot target the operational database.

### P2.3 — Implement repositories and transaction-attempt infrastructure

**Depends on:** P2.1, P2.2.

**Files:** Application `Abstractions/`; Infrastructure `Repositories/`, `ReadQueries/`, `Persistence/UnitOfWork.cs`, and `CheckoutTransactionRunner.cs`.

**Produces:** Focused persistence ports, Result-aware rollback, and clean retry attempts.

- [ ] Implement repository methods and projected no-tracking queries without leaking EF types to Application.
- [ ] Register one context per attempt for participating repositories; implement explicit begin/save/commit and rollback for failed Results, exceptions, and cancellation.
- [ ] Define fresh-scope retry behavior, bounded execution strategy, durable commit verification hook, and sorted variant updates.
- [ ] Prove a returned failure after an immediate update leaves no change; prove direct updates are not overwritten by stale tracked entities.

**Done when:** `TransactionBoundaryTests` pass against SQL Server, including failure-after-first-mutation and cancellation; repositories never commit independently.

## Phase 3 — Accounts and ownership

### P3.1 — Implement Identity, roles, and protected APIs

**Depends on:** P2.2.

**Files:** Infrastructure `Identity/`; Application auth use cases; API `AuthController.cs`/equivalent and authorization configuration.

**Produces:** Register/login/logout/me APIs, real password checks, and explicit admin/customer policies.

- [ ] Configure Identity, customer-only public registration, lockout, account persistence, and controlled first-admin provisioning.
- [ ] Implement documented session and role behavior with API 401/403 responses.
- [ ] Implement resource ownership helpers using the authenticated principal; do not accept user/role ownership from request bodies.
- [ ] Verify wrong passwords, role escalation attempts, anonymous requests, and cross-customer resource access.

**Done when:** Authentication and policy integration tests pass; prototype email-only login and fake tokens are not used by the new API.

### P3.2 — Complete cookie, CSRF, guest-session, and browser integration

**Depends on:** P3.1, P1.2.

**Files:** API CSRF/session middleware; `src/api/httpClient.ts`, `AuthContext.tsx`, and account forms; `tests/e2e/auth.spec.ts`.

**Produces:** Working browser authentication and a stable server-issued guest checkout scope.

- [ ] Configure secure cookies and data-protection settings; bootstrap/validate CSRF and refresh tokens after identity changes.
- [ ] Send the actual password; replace legacy token persistence and update all old bearer-header call sites.
- [ ] Establish guest scope before checkout; define behavior for login/logout during an unresolved guest attempt without exposing another scope's order.
- [ ] Browser-test login, protected mutation, logout, account switching, expired sessions, missing/invalid CSRF, and app restart.

**Done when:** Actual browser tests pass through the dev proxy, and account/CSRF state resets correctly; curl-only evidence is insufficient.

### P3.3 — Persist addresses and wishlist correctly

**Depends on:** P3.2.

**Files:** Customer handlers/queries/controllers; `WishlistContext.tsx`, `AccountPage.tsx`, and customer API module.

**Produces:** Address list/add/delete and wishlist list/add/remove contracts with ownership enforcement.

- [ ] Implement address reads and writes using current-user ownership.
- [ ] Implement idempotent wishlist add/remove and retrieval; remove hardcoded account favorites and handle failed requests visibly.
- [ ] Implement the chosen guest merge rule and clear per-user cached data on account changes.
- [ ] Verify refresh, repeated requests, archived favorites, and customer A/B isolation.

**Done when:** Data survives reload/login, repeated add/remove does not invert state, and another account's information is never shown.

## Phase 4 — Catalog and store administration

### P4.1 — Implement server-driven catalog browsing end to end

**Depends on:** P2.2, P1.2, P0.3.

**Files:** Product/reference queries and public controllers; `src/api/catalogApi.ts`, `ShopPage.tsx`, `App.tsx`, home/product-modal data consumers.

**Produces:** Published-only catalog, full-result filters/sort/page counts, and reliable product-by-ID reads.

- [ ] Implement SQL projections and bounded stable sorting with a tie-breaker.
- [ ] Connect search/filter/sort/page controls; cancel or ignore stale requests and reset page after filter changes.
- [ ] Adapt home collections, wishlists, cart refresh, and product details so none relies on an incomplete initial catalog array.
- [ ] Test three-plus pages, a match only on the final page, changing filters, empty results, and archived/inactive exclusions.

**Done when:** Counts and sorting cover the complete filtered dataset and existing storefront controls keep their intended behavior.

### P4.2 — Implement admin products, variants, and guarded stock changes

**Depends on:** P4.1, P3.1, P2.3.

**Files:** Admin catalog/inventory handlers and endpoints; `AdminPage.tsx` or extracted product/variant/inventory components.

**Produces:** Admin-only merchandise management and auditable inventory updates.

- [ ] Implement published/archived admin reads, product creation with a purchasable default variant, and SKU/variant management.
- [ ] Define partial/full update semantics so omitted variants are not accidentally deleted.
- [ ] Implement stock changes with an expected version or atomic adjustment contract, reason, actor, and timestamp; reject stale absolute counts.
- [ ] Verify customer 403 responses, duplicate SKUs, archival preservation, and concurrent checkout/admin stock changes.

**Done when:** An admin can create and maintain sellable products through the UI and stock edits cannot overwrite concurrent deductions unnoticed.

### P4.3 — Complete images, promotions, and reference administration

**Depends on:** P4.2.

**Files:** `IFileStorage`, `LocalFileStorage`, `FileStorageOptions`, `UploadFileCommand`, `FilesController`, upload/promotions/reference handlers; admin forms; API storage configuration.

**Produces:** Working upload/banner/coupon actions and the chosen category/brand management scope.

- [ ] Validate actual image content and size, generate storage names, serve media safely, and avoid trusting client paths.
- [ ] Implement banner edits and the minimal UI required to use them, preserving Arabic/English values.
- [ ] Implement coupon configuration/archival and reference-data management required by P0.3; preserve historical redemption records.
- [ ] Verify file rejection, restart persistence, expired/inactive promotions, and appropriate admin access.

**Done when:** Included controls persist real changes and images remain available through the documented storage path after restart.

## Phase 5 — Checkout

### P5.1 — Provide authoritative checkout quotes

**Depends on:** P1.3, P4.1, P4.3.

**Files:** Application `Checkout/QuoteCheckout/`, Infrastructure quote/read support, API quote endpoint, `CartContext.tsx`, checkout API client.

**Produces:** `CheckoutQuoteDto` and accepted-quote protocol.

- [ ] Validate and normalize duplicate variant lines and positive quantities; load current published/active variants and coupon rules.
- [ ] Calculate decimal totals and shipping from server data; return a protected quote fingerprint/token and expiry.
- [ ] Replace fabricated coupon metadata and client-subtotal authority in the React preview.
- [ ] Test forged totals, expiry/minimum/cap boundaries, archived variants, and changed prices; ensure quotes never reduce stock.

**Done when:** Displayed totals are server-derived and the client has a defined path to accept a changed quote.

### P5.2 — Implement idempotency coordination and guest response recovery

**Depends on:** P5.1, P3.2, P2.3.

**Files:** Application idempotency contracts; Infrastructure `Checkout/IdempotencyStore.cs`, fingerprint and replay-protection implementations; integration tests.

**Produces:** Key acquisition/replay/conflict behavior and recoverable scoped responses.

- [ ] Implement the SQL key-serialization/reservation algorithm selected in P0.2 before business mutations.
- [ ] Compute canonical fingerprints on the server; bind scope to verified customer/guest identity and enforce key lengths/retention.
- [ ] Preserve protected replay information needed for guest recovery; authorize every replay and keep guest read access for the agreed retention.
- [ ] Use a SQL integration harness with a committed sample order to test parallel keys, payload conflicts, other-shopper isolation, and lost-response recovery. Repeat through real checkout HTTP endpoints in P5.3/P5.4.

**Done when:** The protocol can return the same committed order and access path without duplicating side effects or granting access by key alone.

### P5.3 — Implement atomic order placement and concurrency safeguards

**Depends on:** P5.2, P4.2.

**Files:** Application `Checkout/PlaceOrder/`, order/discount/inventory repositories, transaction runner, SQL integration tests.

**Consumes:** Accepted quote and idempotency protocol. **Produces:** One durable order with snapshots and committed inventory/redemption changes.

- [ ] Revalidate current values and accepted quote after handling completed idempotent replays; check variant/product relationship, publication, and quantities.
- [ ] Enclose key coordination, guarded stock/coupon mutations, snapshots, audits, replay record, and save in one explicit transaction.
- [ ] Commit only successful results; handle failed results, request cancellation, deadlocks/transients, and ambiguous commit acknowledgement without replaying stale entities.
- [ ] Test stock=1 parallel buyers, same-key parallel requests, second-line failure, coupon exhaustion, failure before commit, and lost acknowledgement after commit.

**Done when:** Tests prove one order/deduction/redemption per successful attempt and zero partial changes per rejected attempt.

### P5.4 — Connect checkout and recover confirmation after reload

**Depends on:** P5.3.

**Files:** `CheckoutPage.tsx`, `OrderConfirmationPage.tsx`, `App.tsx`, `src/api/ordersApi.ts`, checkout-attempt storage helper, and the minimal authorized `GetOrderQueryHandler`/order-detail endpoint.

**Produces:** Working guest/account checkout and recoverable confirmation state.

- [ ] Persist the attempt key and payload/quote identity before sending; retain them for uncertain failures and replace them only for a deliberate new attempt.
- [ ] Attach the correct credentials, display price/stock conflicts, and request confirmation of a changed quote.
- [ ] Implement the owner/guest-authorized order-detail endpoint and minimal URL/view restoration or explicit saved-view restoration with order ID/access credential, followed by an API fetch.
- [ ] Test hard reload, retry after lost response, login-state changes, expired guest access, back/forward behavior, and cart clearing only after confirmed success.

**Done when:** A guest and an account user can order, refresh confirmation, and recover from network loss without another order being created.

## Phase 6 — Fulfillment and customer history

### P6.1 — Enforce order transitions and exactly-once cancellation

**Depends on:** P5.3.

**Files:** Order state methods; cancel/status handlers; inventory restoration; account/admin action controls.

**Produces:** Valid transitions, authorized cancellation, one-time restock, and history.

- [ ] Enforce the P0.2 transition matrix; no un-cancel or arbitrary enum assignment.
- [ ] Restore stock using atomic arithmetic inside the same transaction as the guarded order-state change and restoration flag/audit.
- [ ] Apply the decided coupon policy and prohibit cancellation that conflicts with payment/fulfillment rules.
- [ ] Test simultaneous cancels, cancellation versus shipment/collection, restoration versus another checkout, and forged customer ownership.

**Done when:** Repeated/concurrent cancellation restores once, preserves audit/history, and never authorizes a customer against another order.

### P6.2 — Record COD collection separately and safely

**Depends on:** P6.1.

**Files:** Payment collection handler/endpoint, order payment fields/history, admin collection action.

**Produces:** Authorized, auditable, idempotent collection behavior.

- [ ] Implement the frozen eligibility rule and record amount, actor, server time, and permitted collection metadata.
- [ ] Treat repeated collection as a safe replay or documented conflict; enforce concurrent state protection.
- [ ] Ensure shipping/delivery updates never implicitly collect money and cancellation cannot erase a collected payment.
- [ ] Test duplicate collection, invalid states, user tampering, and collection/cancellation races.

**Done when:** Payment history has one valid collection action and fulfillment remains a separate state machine.

### P6.3 — Complete customer/admin order views and metrics

**Depends on:** P6.1, P6.2, P3.3.

**Files:** Order/metrics read queries, customer/admin endpoints, `AccountPage.tsx`, admin order/history/metrics components.

**Produces:** Paged owned order history, guest read-only details, admin management, and defined dashboard totals.

- [ ] Implement customer, admin, and guest access paths with consistent DTO snapshots and paging.
- [ ] Render legal next actions, collection status, cancellation results, and historical details in the existing UI.
- [ ] Define whether each metric means order value, collected revenue, or cancelled totals; calculate using SQL data with declared time boundaries.
- [ ] Verify final-state guest access, customer isolation, product edits after purchase, and dashboard totals against known fixtures.

**Done when:** Every order view is authorized and historical, and the dashboard's financial labels match its calculations.

## Phase 7 — Full integration and cutover

### P7.1 — Run the critical failure and concurrency suite

**Depends on:** P6.3, P5.4.

**Files:** Integration tests for checkout, retries, inventory, coupons, authorization, and migrations.

**Produces:** Recorded evidence for the five Review Focus conditions and original test matrix.

- [ ] Run real SQL tests with independent contexts/connections and deterministic synchronization where possible; avoid sleep-based race guesses.
- [ ] Exercise returned-failure rollback, concurrency, duplicate replay, connection failure, historical snapshots, and unsafe direct-write constraints.
- [ ] Verify cleanup cannot delete an unrelated database and test logs contain no credentials.
- [ ] Fix demonstrated failures and rerun the affected suite; record any genuinely unavailable fault-injection check.

**Done when:** Critical invariants pass on SQL Server. A sequential happy-path test is not accepted as concurrency evidence.

### P7.2 — Verify all included frontend flows in both languages

**Depends on:** P7.1.

**Files:** Frontend API adapters, included feature components, localization dictionary, browser tests.

**Produces:** Complete screen-to-contract acceptance results.

- [ ] Walk anonymous browse/quote/order, customer login/addresses/wishlist/orders/cancel, and admin merchandise/promotions/fulfillment/collection.
- [ ] Verify Arabic/RTL and English layouts, localized errors, empty/loading/error states, and keyboard/form behavior for changed controls.
- [ ] Check all reported missing UI features against P0.3; implement included ones and remove fake-success behavior from deferred ones.
- [ ] Run frontend type/build checks and the relevant browser suite against the real API.

**Done when:** Every included user action has a real persistent outcome and there is no hidden fallback to mock data.

### P7.3 — Reconcile data and retire the mock runtime

**Depends on:** P7.2, P0.1.

**Files:** Controlled import/reconciliation script, app startup scripts, dependency manifests, cutover documentation.

**Produces:** One authoritative runtime and a recoverable cutover record.

- [ ] Stop prototype writes for the cutover window; reconcile its latest catalog, user/order decisions, IDs, and totals with SQL.
- [ ] Keep a recoverable backup and source-history checkpoint; verify current edits were not replaced with old seed values.
- [ ] Remove legacy runtime wiring only after reconciliation and end-to-end acceptance; remove dependencies only when no remaining use exists.
- [ ] Start from clean documented commands and prove new orders persist after restart.

**Done when:** The active app uses .NET/SQL exclusively, source data is accounted for, and rollback materials remain available.

## Phase 8 — Release preparation

### P8.1 — Prepare production configuration and operations

**Depends on:** P7.3.

**Files:** `backend/README.md`, `docs/backend/DEPLOYMENT.md`, configuration examples, provisioning/migration and publish scripts.

**Produces:** Reviewable IIS/SQL deployment and recovery instructions.

- [ ] Specify production SQL offering, runtime patch prerequisites, app-pool identity/database permissions, and separate schema-deployment credentials.
- [ ] Document HTTPS, protected data-protection keys, upload path/ACLs, secret injection, readiness, logs, and admin setup.
- [ ] Include exact provisioning and idempotent migration commands, SPA publication/fallback, and JSON API-404 behavior.
- [ ] Document database/uploads/key backups, restore procedure, rate-limit settings, unresolved business decisions, and unavailable external integrations.

**Done when:** A second engineer can prepare the environment without guessing credentials, storage ownership, or deployment order.

### P8.2 — Assemble and verify the release candidate

**Depends on:** P8.1.

**Files:** Release outputs and `docs/backend/RELEASE_CHECKLIST.md`.

**Produces:** Versioned release package and actual staging smoke/recovery results.

- [ ] Build the frontend and backend release package; inspect included configuration for secrets and excluded mock/dev content.
- [ ] Apply migrations to an isolated staging database and verify fresh startup and subsequent restart.
- [ ] Smoke-test storefront, login, guest/customer checkout, admin collection, uploads, and confirmation access through the deployed topology.
- [ ] Exercise a restore/recovery rehearsal where available, then report passed, failed, and blocked checks with the release reference.

**Done when:** Release evidence is complete for the available environment; a live rollout remains an explicitly authorized deployment action.

## 8. Commands and evidence conventions

These command forms assume the proposed solution paths. Adjust once in P0.1 if the actual repository uses different names, then use the recorded versions consistently.

```bash
dotnet build backend/LumaBeauty.sln
dotnet test backend/tests/LumaBeauty.UnitTests --filter FullyQualifiedName~PricingTests
dotnet test backend/tests/LumaBeauty.IntegrationTests --filter FullyQualifiedName~TransactionBoundaryTests
dotnet ef migrations script --idempotent --project backend/src/LumaBeauty.Infrastructure --startup-project backend/src/LumaBeauty.Api --output backend/db/LumaBeauty.sql
npm run lint
npm run build
```

Confirm whether `npm run lint` actually performs type checking, linting, or both. Add a named type-check command if necessary. Wire the existing pricing tests into an explicit frontend test command rather than assuming the build runs them. Use the available browser test tool; record manual browser verification when automation is unavailable.

Each task handoff records:

- Task ID and status: not started / in progress / blocked / complete.
- Changed files and contracts.
- Exact verification commands and observed results.
- Data/schema effects.
- Remaining risks or decisions.
- The next eligible task ID and the minimal context it needs.

## 9. Delegation and sequencing

Default to the numbered phase order. Implement one task at a time for a single coding agent. Schema mappings must precede migrations and the SQL fixture (P2.2); transaction infrastructure (P2.3) then uses that fixture for acceptance. A second agent may prepare repository code in parallel only if shared registrations and migrations retain one owner. Catalog reads and auth/customer work can also overlap after their prerequisites if frontend/shared files have a single owner.

Keep schema ownership, shared API contracts, checkout transactions, stock accounting, and mock cutover coordinated. Do not send independent agents conflicting instructions to edit `ApplicationDbContext`, `Program.cs`, the same migration, or shared React contexts simultaneously.

For constrained context/token budgets, pass the agent this document, `AGENT_PROGRESS.md`, the current task, and relevant source files. Maintain one compact progress record; do not ask every new agent to rediscover the entire app. Use a focused reviewer for authentication, checkout/idempotency, and release gates.

## 10. Starter prompt for the coding agent

Read `PLAN.md` and `LumaBeauty_Agent_Runbook.md`. Use the runbook's corrections when the two documents differ, and verify reported repository/environment facts before relying on them.

Execute **Phase 0 only**, starting with P0.1. Complete P0.1, P0.2, and P0.3 in dependency order. Produce the baseline, decision log, API contract fixtures, acceptance matrix, and progress record. Preserve the existing UI and all existing data. Do not start backend implementation in this pass.

For each task, report the actual evidence and any blocker. Ask only about a material business or data decision that the repository and documented defaults cannot resolve. Finish with completed task IDs, unresolved decisions, and the next eligible task.

### Continuation prompt

Read the runbook and `docs/backend/AGENT_PROGRESS.md`. Execute **Phase [number] only**, beginning with its first incomplete task whose prerequisites are complete. Use the established interfaces and decisions, keep changes within scope, run the task's meaningful checks, and update progress after each task. Do not restart completed phases or claim unrun checks passed. At the phase gate, summarize deliverables, evidence, blockers, and the next phase.

## 11. Technical references

The uploaded `PLAN.md` supplies application-specific observations. These primary sources support the framework/platform corrections; they do not verify the local repository.

- **S1:** Microsoft, [EF Core transactions](https://learn.microsoft.com/en-us/ef/core/saving/transactions).
- **S2:** Microsoft, [ExecuteUpdate and ExecuteDelete](https://learn.microsoft.com/en-us/ef/core/saving/execute-insert-update-delete).
- **S3:** Microsoft, [EF Core connection resiliency](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency).
- **S4:** Vite, [Server options](https://vite.dev/config/server-options).
- **S5:** Microsoft, [ASP.NET Core antiforgery](https://learn.microsoft.com/en-us/aspnet/core/security/anti-request-forgery?view=aspnetcore-10.0).
- **S6:** Microsoft, [SQL Server collation and Unicode support](https://learn.microsoft.com/en-us/sql/relational-databases/collations/collation-and-unicode-support).
- **S7:** Microsoft, [Applying EF Core migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying).
- **S8:** Microsoft, [SQL Server 2022 editions](https://learn.microsoft.com/en-us/sql/sql-server/editions-and-components-of-sql-server-2022?view=sql-server-ver16).
