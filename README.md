# LumaBeauty Backend

ASP.NET Core 10 Web API for the Luma Beauty storefront (React 19 + Vite), backed by SQL Server.
Clean Architecture, focused repositories, a Result-aware Unit of Work, and HttpOnly cookie authentication.

Other documents: `docs/backend/DECISIONS.md` (why), `API_CONTRACTS.md` (what the API promises),
`ACCEPTANCE.md` and `TEST_EVIDENCE.md` (what is proven), `CUTOVER.md` (retirement of the prototype),
`DEPLOYMENT.md` (how to prepare and release an environment), `RELEASE_CHECKLIST.md` (evidence for the current candidate).

---

## 1. Architecture

```
backend/
  LumaBeauty.sln
  src/
    LumaBeauty.Domain           entities, value objects, invariants (no EF/AspNet/Identity)
    LumaBeauty.Application      use cases, DTOs, validation, ports, pricing rules
    LumaBeauty.Infrastructure   EF Core, SQL Server, Identity, repositories, read queries, storage, retention, import
    LumaBeauty.Api              minimal-API endpoints, the server-rendered administration area (/admin), auth/CSRF, hosting hardening, health, composition
  tools/
    LumaBeauty.LegacyData       import the prototype's db.json and independently reconcile SQL against it
  tests/
    LumaBeauty.UnitTests        pricing, address rules, transitions, quote token, architecture boundaries
    LumaBeauty.IntegrationTests every behaviour against isolated SQL Server databases (see section 6)
  db/
    provision.sql               create the database with collation Arabic_100_CI_AI (parameterised)
    LumaBeauty.sql              the idempotent schema script a deployment applies (generated, committed)
    grant-deploy-access.sql     deployment identity: may apply the schema, nothing else
    grant-runtime-access.sql    web application identity: read/write rows and take order numbers, no DDL
    verify-runtime-permissions.sql  proves both of the above
  scripts/
    Build-Release.ps1           frontend + backend gates, publish, package, manifest, zip + sha256 (-FrontendRoot: the storefront checkout, default ../FrontEnd)
    Update-SchemaScript.ps1     regenerate (or -Check) db/LumaBeauty.sql after a migration
    Rehearse-Release.ps1        stand a release package up as an isolated local staging copy, restart it, and
                                prove a restore from backup (Up | Restart | RestoreRehearsal | Down)
```

Dependency direction is enforced by tests: Domain references no framework; Application references no
Infrastructure.

### Repositories and Unit of Work

- **Focused repositories** (`IProductRepository`, `IOrderRepository`, `IDiscountRepository`, …) expose only
  the operations use cases need. No generic CRUD repository, no `DbSet`/`IQueryable` across the boundary.
- **Read queries** (`IProductReadQueries`, `IOrderReadQueries`, `IPromotionReadQueries`) do no-tracking
  projections and SQL-side filtering/sorting/paging.
- **`IUnitOfWork`** exposes `SaveChangesAsync`. Every repository in a request shares the same scoped
  `ApplicationDbContext`; repositories never save on their own — the use case owns the commit boundary.
- **`ITransactionRunner`** is the Result-aware boundary: a returned failure rolls back, a success is saved
  and committed, exceptions roll back. It runs inside EF's retrying execution strategy and opens a **fresh
  DI scope per attempt**. A transient failure *before* COMMIT is retried as a whole; a failure *during* COMMIT
  is never re-executed — the outcome is verified (checkout) or reported as 503 `OutcomeUnknown`
  (`DECISIONS.md` D-TX-6).
- **Checkout** reserves the idempotency key first (unique `(Scope, Key)` with binary collation), then inside
  one transaction: revalidates the quote, conditionally deducts stock (`UPDATE … WHERE Stock >= @q`),
  conditionally increments coupon usage, writes the order + snapshot + status history + redemption + inventory
  audit, completes the idempotency row, and commits. Any failure rolls all of it back and releases the
  reservation so the same key is retryable.

---

## 2. Prerequisites

- .NET SDK 10.0.x (`dotnet --version`); `dotnet tool restore` installs the pinned `dotnet-ef`
- SQL Server 2022 (Developer edition is fine for development and tests) and `sqlcmd`
- Node.js and npm for the frontend

Verified on: .NET SDK 10.0.301 (runtime 10.0.14), SQL Server 2022 Developer 16.0, Node 24.11.

## 3. Database

The database is created **separately** from the schema, so that its collation is never left to a server default
(Arabic names sort and compare under `Arabic_100_CI_AI`). In Development the API refuses to start against a missing
database or one with another collation, and `/health/ready` reports it anywhere.

```bash
# once per environment
sqlcmd -S localhost -E -C -b -v DatabaseName=LumaBeauty RecoveryModel=SIMPLE -i backend/db/provision.sql
```

In Development the API applies pending migrations when it starts (`Database:MigrateOnStartup`), and loads the sample
catalog the first time it finds the database empty (`Seed:Catalog`). Outside Development nothing is ever migrated by
the application: the deployment applies the script below.

```bash
# the script a deployment applies (idempotent: run it on every release; plain sqlcmd works, no -I needed)
sqlcmd -S localhost -E -C -b -d LumaBeauty -i backend/db/LumaBeauty.sql

# after adding a migration: regenerate the script and commit it (the release build and a test check it)
dotnet ef migrations add <Name> --project backend/src/LumaBeauty.Infrastructure --startup-project backend/src/LumaBeauty.Api
powershell -File backend/scripts/Update-SchemaScript.ps1
```

`-C` trusts the server certificate and suits a local development server only; use a trusted certificate elsewhere.

## 4. Secrets (development)

Never commit credentials. Use user-secrets:

```bash
dotnet user-secrets set "AdminSetup:Email" "admin@lumabeauty.com" --project backend/src/LumaBeauty.Api
dotnet user-secrets set "AdminSetup:Password" "choose-a-strong-password" --project backend/src/LumaBeauty.Api
dotnet user-secrets set "DemoSeed:CustomerPassword" "choose-another-password" --project backend/src/LumaBeauty.Api
# optional: sending the password-reset email through Gmail
dotnet user-secrets set "Email:Smtp:UserName" "<gmail address>" --project backend/src/LumaBeauty.Api
dotnet user-secrets set "Email:Smtp:Password" "<16-character app password>" --project backend/src/LumaBeauty.Api
```

- `AdminSetup:*` creates the first administrator at startup, in Development only. Elsewhere use
  `dotnet LumaBeauty.Api.dll --setup-admin` (`DEPLOYMENT.md`).
- `DemoSeed:CustomerPassword` creates the demo customer `sarah@example.com`, only when `DemoSeed:Enabled` is true
  (Development). A non-Development host refuses to start with it enabled.
- `Email:Smtp:UserName` and `Email:Smtp:Password` (a Gmail address and its 16-character App Password; Google
  account, 2-Step Verification, <https://myaccount.google.com/apppasswords>) are optional. Password reset by email works
  only once they are set; without them the reset request answers 503 `EmailUnavailable`. The link base
  `PasswordReset:LinkBaseUrl` is `http://localhost:5173` in `appsettings.Development.json`. `DEPLOYMENT.md` section 6
  lists every email setting.
- `Quotes:SigningKey` (HMAC key for checkout quote tokens, at least 32 characters) is required outside
  Development; in Development a random key is generated at startup.

## 5. Run

```bash
# terminal 1 — API (migrates and seeds in Development)
npm run dev:api          # dotnet run --project backend/src/LumaBeauty.Api --launch-profile https

# terminal 2 — React
npm run dev              # Vite on http://localhost:5173
```

Open <http://localhost:5173>. Vite proxies `/api` and `/media` to the API address in `FrontEnd/.env.development`
(`VITE_API_URL`, `https://localhost:7108`), so the browser sees one origin and the HttpOnly `luma_auth` / `luma_guest`
cookies remain first-party. Calling the HTTPS API straight from the HTTP page does not work: the browser refuses the
`SameSite=Lax` cookies of a cross-scheme request, so sign-in fails.

- API: <https://localhost:7108> — OpenAPI document `/openapi/v1.json`, Swagger UI `/swagger` (Development, or
  `OpenApi:Enabled=true`). It needs the development certificate: `dotnet dev-certs https --trust` (once).
- Health: `/health/live` (process) and `/health/ready` (database, schema, upload folder, release version)
- `npm run dev:api` and the IDE's `https` launch profile (`Properties/launchSettings.json`, `applicationUrl`
  `https://localhost:7108;http://localhost:5001`) start the same API on the same address, so either works with the
  storefront. The IDE and `dotnet watch` also open Swagger by themselves (`launchBrowser`, `"launchUrl": "swagger"`);
  plain `dotnet run` never opens a browser, so browse to <https://localhost:7108/swagger>.
- To point the storefront at another API address, change `VITE_API_URL` in `FrontEnd/.env.development` (or set it in
  the shell for one run) and start the API on that address.

### Administration pages (`/admin`)

Day-to-day shop administration is a server-rendered MVC area in this project (`src/LumaBeauty.Api/Areas/Admin`),
served by the same host as the API. Sign in at <https://localhost:7108/admin> (or `/admin` on the Vite address, which
proxies it) with an administrator account; the storefront's `luma_auth` cookie is the session for both, so signing in
on either signs in on the other. A customer account is not let in. The first administrator is created in
Development by `AdminSetup:*` (section 4) and elsewhere by `dotnet LumaBeauty.Api.dll --setup-admin` (`DEPLOYMENT.md`).

| Menu | What it does |
|---|---|
| Dashboard | the shop's figures (the API's own `GET /admin/metrics`), recent orders, low stock |
| Catalog | products with variants, shades and images; brands; categories; stock levels, adjustments and the ledger; **price scraper** (another shop's price for each variant, and applying it) |
| Marketing | coupons (usage, redemptions); homepage banners (order, switch on/off) |
| Sales | orders (status, cancel, cash on delivery, printable slip, **new order for a customer**); customers (profile, addresses, orders, block/unblock) |
| Insights | sales, product, coupon and stock reports with CSV export |

How it is built (the reasons are `DECISIONS.md` section 18):

- Controllers call Application handlers only; `AdminAreaRulesTests` fails the build of anything that reaches into
  Infrastructure, EF or Identity, that has an action without an HTTP verb, that changes data on a GET, that links to a
  page that does not exist, or that puts script inline in a view (the Content-Security-Policy would block it).
- Every unsafe request needs the antiforgery token. Pages post forms; the few scripts (`AdminAssets/js/pages`) send JSON
  with `X-XSRF-TOKEN`. Nothing a page posts is trusted as a price or a total.
- Static files live in `AdminAssets/` (not `wwwroot`) and are served at `/admin-assets`; Bootstrap and Bootstrap Icons
  are vendored with their licences. The folder is published with the application.
- The pages are in English; product, brand and category text keeps its English and Arabic fields.
- Adding a module: derive from `AdminControllerBase`, mark it `[AdminNav("Title", "bootstrap-icon", order, Group = "…")]`,
  give it a `GET Index`, add Application handlers for what it reads and changes, and follow `CouponsController` (the
  reference module). The sidebar finds it by itself.

### Price scraper (`/admin/scraper`, Catalog → Price scraper)

Compares each variant with the same item at another shop. Paste the address of that shop's product page, press
*Check price*, and the list shows its price beside ours and the gap; *Apply* sets our price to it, less the reduction typed
beside the button. *Check all linked pages* reads every linked page in turn (one request per page, with a pause and a Stop
button); *Apply all recent prices* applies every price that is in EGP, was read in the last 7 days and would move ours by at
most half, and lists what it left alone. Nothing changes a price by itself: reading and applying are separate actions, and
an applied price is recorded on the reading it came from (who, when, to what). Each variant keeps its readings (*History*).

- A page is read by a plain request first and, when that finds no price, by a real Chrome or Edge, which has to be installed
  on the host (`Scraper:Browser:ExecutablePath` names one; with none installed only the plain request is used). The browser
  is there for shops that answer an automated plain request with an empty page or only show a price to a real browser
  (Carrefour Egypt answered a test probe that way); on the shops tried, both engines read the same price.
- The host needs outbound HTTPS. Only public web addresses on ports 80 and 443 are fetched, never the server's own network
  (`DECISIONS.md` D-ADMIN-16).
- A shop that hides its prices from automated visitors (Jumia's Cloudflare check, for one) ends as "No price was found on
  that page" or "The shop refused the check"; no price is guessed. A price shown only to signed-in visitors, or for a chosen
  delivery area, is not found either.
- Settings are the `Scraper` section (`DEPLOYMENT.md` section 6).

## 6. Tests

```bash
dotnet build backend/LumaBeauty.sln
dotnet test backend/LumaBeauty.sln                 # unit + SQL Server integration tests

npm run lint        # type-checks the app and the browser tests
npm test            # storefront pricing and validation tests
npm run build       # Vite production build
npm run test:e2e    # real browser, EN + AR, against a fresh API publish
```

Integration tests never touch the operational database. Each class creates `LumaBeauty_Test_<32 hex>` on the
configured server with `COLLATE Arabic_100_CI_AI`, applies the migrations and drops exactly that name; the guard
refuses any other name and any non-local server (`LUMA_TEST_SQL` selects the server;
`LUMA_TEST_ALLOW_REMOTE=true` is required for a remote, disposable one). Contention tests hold a row lock from a
separate connection instead of sleeping (`VIEW SERVER STATE` is needed to watch the queue). Fault tests inject
failures into the real EF pipeline, and one severs a live connection with `KILL` (`ALTER ANY CONNECTION`).
`DeploymentScriptTests` executes the committed scripts: `LumaBeauty.sql` against an empty database (it must equal the
migrations and be repeatable), and `provision.sql`, both grant scripts and `verify-runtime-permissions.sql` as the identities
they are written for. `LUMA_TEST_RUNTIME_GRANT=true dotnet test …` is the release gate that runs the whole integration suite
with the application's connections limited to exactly what `grant-runtime-access.sql` gives its identity.

A run that is killed halfway can leave a `LumaBeauty_Test_*` database behind. It is safe to drop by exact name:

```sql
-- lists them, then drop each with ALTER DATABASE [<name>] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [<name>];
SELECT name FROM sys.databases WHERE LEN(name) = 48 AND name LIKE 'LumaBeauty[_]Test[_]%';
```

`npm run test:e2e` builds the storefront, publishes the API (Release) into `artifacts/e2e/api`, creates a
`LumaBeauty_E2E_<32 hex>` database, runs the specs in Chrome/Edge and drops that database afterwards.
`--attach <url>` runs the same specs against a deployed instance (`DEPLOYMENT.md`).

`scripts/Build-Release.ps1 -Version <x.y.z>` runs every gate (frontend type-check, tests and build; backend unit and
integration tests; schema script check), then publishes, inspects and zips the package. Stop `npm run dev` and
`npm run dev:api` first and start them again afterwards: the build begins with `npm ci`, which cannot replace a module the
Vite dev server holds open (`EPERM` on `lightningcss`) and leaves `node_modules` half-deleted when it fails, and a running
API locks the DLLs the tests rebuild.

## 7. Authentication and API conventions

- Session: HttpOnly cookie `luma_auth`, `SameSite=Lax`, 7-day sliding, `Secure` outside Development. The security
  stamp is checked on every request and rotated at logout, so a copied cookie dies when the user signs out (and
  signing out ends the account's sessions everywhere).
- CSRF: `GET /api/v1/auth/csrf` returns `{ token, headerName }`; every unsafe API request must echo
  `X-XSRF-TOKEN`. The frontend client refreshes automatically after login/logout and retries once on failure.
- Guest checkout: `POST /api/v1/guest/session` issues an HttpOnly `luma_guest` cookie (hash stored server-side).
  Order reads are authorized by the owning session **or** that cookie, for 30 days from placement; an order number
  alone grants nothing, and anyone else gets 404.
- Errors: RFC 9457 problem details with `errorCode`, `traceId`, `errors` (field map) and `context`.
- Money: `decimal(18,2)`, EGP, `MidpointRounding.AwayFromZero`; delivery is 50 EGP below a 600 EGP
  pre-discount subtotal; no tax exists in this product.
- Password recovery: `POST /api/v1/auth/forgot-password` and `POST /api/v1/auth/reset-password`. The reset link is
  emailed (Gmail SMTP) and carries the token in the URL fragment (`/#reset-password?email=…&token=…`); an unknown,
  blocked, expired or used token gets one 400 `InvalidResetToken`, and the request answers 204 whether or not the
  account exists. A successful reset ends every session of the account. Without the email settings the request
  answers 503 `EmailUnavailable` (`DECISIONS.md` D-AUTH-5).

## 8. Prototype data

`backend/tools/LumaBeauty.LegacyData` moves the prototype's `data/db.json` into SQL Server and proves the result:

```bash
dotnet run --project backend/tools/LumaBeauty.LegacyData -- import    --source data/db.json --connection "<sql>" --scope full
dotnet run --project backend/tools/LumaBeauty.LegacyData -- reconcile --source data/db.json --connection "<sql>" --scope full
```

`--scope catalog` imports reference data and products only (no orders); `--dry-run` rolls back; `reconcile
--ignore-stock` is for a database that has been selling. Exit code 0 means identical, 1 means differences (named),
2 means a usage or connection error. Passwords are never printed. `CUTOVER.md` records the run.

## 9. Scope

Phases 0–8 are implemented: catalog, accounts, checkout, order lifecycle (cancellation with exactly-once restock),
admin order management, COD collection, metrics, the failure and concurrency suite, the browser suite in both
languages, retirement of the Express prototype, and release packaging. On top of that the server-rendered
administration area is built (catalog, stock, marketing, orders including orders entered by an administrator,
customers, reports, price comparison with other shops). Not built: online payment, tax, e-mail receipts,
customer profile editing, supplier/purchasing screens, spreadsheet product import (`DECISIONS.md` sections 17 and 18).
