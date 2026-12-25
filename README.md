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
    LumaBeauty.Api              JSON API controllers, the server-rendered administration area (/admin), auth/CSRF, hosting hardening, health, composition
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
- Health: `/health/live` (process) and `/health/ready` (database, schema, upload folders, release version)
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
| Catalog | products with variants, shades and images; brands; categories; stock levels, adjustments and the ledger; **files** (every uploaded picture and document); **price scraper** (another shop's price for each variant, and applying it) |
| Marketing | coupons (usage, redemptions); homepage banners (order, switch on/off) |
| Sales | orders (status, cancel, cash on delivery, printable slip, **new order for a customer**); customers (profile, addresses, orders, block/unblock) |
| Shopping assistant | the switch that shows the assistant to customers, the AI provider and model that answer, a button that sends a test message, the limits and the day's usage (read-only), and **analytics** — sessions started and chatted, the skin type, concern and budget chosen, the products recommended and how often they were opened or added to the bag, and what the model cost. The provider's address and key are deployment configuration and never appear on the page. |
| Insights | sales, product, coupon and stock reports with CSV export |

How it is built (the reasons are `DECISIONS.md` section 18):

- Every HTTP entry point — the JSON controllers under `Controllers/` and the administration controllers under
  `Areas/Admin/Controllers/` — injects one `IMediator` and sends a request record
  (`await _mediator.Send(new CreateBrandCommand(input), cancellationToken)`). No controller resolves a use-case class
  directly; `ArchitectureTests.Controllers_reach_the_application_only_through_the_mediator` fails the build if one does.
  The contracts are `Application/Common/Mediation` (no dependencies); the implementation is
  `Infrastructure/Mediation/Mediator.cs`, which resolves the handler once per request type and caches the invoker.
- A use case is one file: `Application/UseCases/<Aggregate>/<Queries|Commands>/<Name>/<Name>Query.cs` (or `…Command.cs`),
  holding the request record and its sealed handler, in a namespace that spells the same path
  (`UseCases.Brands.Commands.CreateBrand`). The handler implements `IRequestHandler<XxxCommand, Result<T>>` and names its
  request parameter `query` or `command`. Registration is by convention — any class implementing that interface is
  registered scoped — so a new use case needs no registration line. `ArchitectureTests.Every_use_case_follows_the_layout_its_name_dictates`
  fails the build when a use case is misplaced or misnamed.
- A query carries its filter values as flat parameters (`GetStockListQuery(string? Search, string? State, bool ActiveOnly, …,
  int Page, int PageSize)`), the controller passes them one by one, and a read port that serves it takes the query itself.
  A command that arrives with a body wraps that body (`CreateBrandCommand(BrandWriteDto Input)`).
  Each aggregate keeps what its use cases share in `Common/` (rules, error codes) and its validators in `Validators/`;
  the public DTOs and ports stay in `Application/<Area>/…Contracts.cs`.
- Validation runs in the pipeline (`Common/Validation/ValidationBehavior`) before the handler, through
  FluentValidation validators registered from the Application assembly. A failed request answers with
  `Result.Fail(AppError.Validation(fields, …))` — **never an exception** — because the field messages have to reach
  a Razor form's `ModelState` and the storefront's problem-details `errors` object. Field names are declared with
  `OverridePropertyName` in the exact casing the form or the JSON body uses (`name`, `name.ar`, `logoUrl`).
- A pure shape, range or format check on the request belongs in a validator under
  `UseCases/<Aggregate>/Validators/`. A rule that needs a loaded entity, a database answer, or a per-caller
  composition stays in the handler — see `REFACTOR_PLAN_MEDIATOR.md` §13.1 for the three rule sets that stay, and why.
- Controllers call Application handlers only; `AdminAreaRulesTests` fails the build of anything that reaches into
  Infrastructure, EF or Identity, that has an action without an HTTP verb, that changes data on a GET, that links to a
  page that does not exist, or that puts script inline in a view (the Content-Security-Policy would block it).
- Every unsafe request needs the antiforgery token. Pages post forms; the few scripts (`AdminAssets/js/pages`) send JSON
  with `X-XSRF-TOKEN`. Nothing a page posts is trusted as a price or a total.
- Static files live in `AdminAssets/` (not `wwwroot`) and are served at `/admin-assets`; Bootstrap and Bootstrap Icons
  are vendored with their licences. The folder is published with the application.
- The pages are in English; product, brand and category text keeps its English and Arabic fields.
- Adding a module: derive from `AdminControllerBase`, mark it `[AdminNav("Title", "bootstrap-icon", order, Group = "…")]`,
  give it a `GET Index`, add the use cases it needs under `Application/UseCases/<Aggregate>/` (one folder per use case,
  record and handler in one file, optional validator in `Validators/`), and follow `CouponsController` (the reference
  module). Every action sends through `IMediator`; the sidebar finds the module by itself.

### Files: images and documents (`/api/v1/files`)

Everything a person uploads goes through one use case (`UseCases/Files`) and one controller (`FilesController`): one folder
layout, one set of rules and one table for it. Every caller uses the API — the storefront's admin screens, and the
administration pages, whose forms carry an address and never a file.

| Request | What it does |
|---|---|
| `POST /api/v1/files/images` | stores a JPEG, PNG or WebP (≤ 5 MB) and answers `201 { id, kind, fileName, contentType, sizeBytes, url, uploadedAtUtc }`; `url` is `/media/<guid>.<ext>`, a public address |
| `POST /api/v1/files/documents` | stores a PDF, Word `.docx`, Excel `.xlsx`, CSV or text file (≤ 8 MB); `url` is `/api/v1/files/<id>`, never a public file |
| `GET /api/v1/files/{id}` | sends a stored file back as an attachment (administrator only) |
| `GET /api/v1/files` | one page of what was uploaded, newest first (`?kind=image\|document`, `?search=`, `?page=`, `?pageSize=`), administrator only |

- **One uploader, every page.** `Views/Shared/_Uploader.cshtml` plus `AdminAssets/js/file-upload.js` is the control the
  brand, category, banner, product and file pages use. A chosen file is sent to the API at once and the address that comes
  back fills the form's address field (`data-uploader-target`) and its preview; each stored file also raises
  `luma:file-uploaded`, which is how the product form adds an image row per picture. A form therefore posts no bytes and
  needs no `enctype`; a picture that was stored survives a refused save, because it is just text in a field. Pasting an
  address by hand still works, which is what the pages do without JavaScript.
- **The library is `Catalog → Files` (`/admin/files`)** and the storefront admin's *Files & Documents* tab. It lists what
  has been uploaded with its size, kind and address, uploads either kind, and is the only way to reach a document, which
  has no public address. Nothing deletes a file yet: an abandoned upload stays until someone clears the folder.
- **Where the files live is one setting**, `FileStorage:RootPath` in `appsettings`: images in `<RootPath>\images` (served at
  `/media`), documents in `<RootPath>\documents`. In `appsettings.Development.json` it is `D:\Programming\luma-beauty`; anywhere
  else it is required, absolute and outside the application folder (`DEPLOYMENT.md` section 6). To move the files, move the two
  folders and change that one value: the database records hold no path. `ImagesFolder`, `DocumentsFolder` and `PublicBasePath`
  sit beside it with the defaults above.
- **What is recorded is in its own schema**: `document.Files` (id, kind, the name as uploaded, the generated name on disk,
  the content type recognised, size, who uploaded it, when). Everything else stays in `dbo`.
- **What a file is, is decided by its bytes**, never by its name or the type the browser declared (`FileSignatures`), and it is
  stored under a generated name, so a client cannot choose a path or an extension. The rules (formats, 5 MB / 8 MB) are code in
  `Application/Files/FilePolicy.cs`. `UploadFileCommandValidator` checks what can be known before the bytes are read; the handler
  checks the bytes. A file is written before its record and taken back if the record cannot be saved, so neither exists alone.
- **Messages are localized.** The caller sends `Accept-Language: en` or `ar` (the storefront sends the language its visitor
  chose). A refusal's `errors.file` and `detail`, every error `title` and the answers the pipeline words itself (401, 403, 404,
  413, 429, 500 …) come back in that language, and in English for anything else. Only the UI culture follows the header; number
  and date formatting stay fixed. The text is in resource files (`Application/Localization/ApplicationMessages(.ar).resx`,
  `Api/Common/ApiMessages(.ar).resx`) and `MessageCatalogTests` fails the build when a message has no English or no Arabic text.
  Messages that older use cases word themselves are still English, and the `/admin` pages stay English (their culture is
  pinned): to move one over, give it a key and both texts.

### Price scraper (`/admin/scraper`, Catalog → Price scraper)

Compares each variant with the same item at another shop. Paste the address of that shop's product page, press
*Check price*, and the list shows its price beside ours and the gap; *Apply* sets our price to it, less the reduction and
plus the increase typed beside the button. *Check all linked pages* reads every linked page in turn (one request per page,
with a pause and a Stop button); *Apply all recent prices* applies every price that is in EGP, was read in the last 7 days
and would move ours by at most half, and lists what it left alone. Nothing changes a price by itself: reading and applying
are separate actions, and an applied price is recorded on the reading it came from (who, when, to what). Each variant keeps
its readings (*History*).

A product has **one price**: saving a product (or applying a scraped price) sets that price on every one of its variants, so a price edit shows on the storefront, in the cart and in the scraper tab at once. Variants differ only in shade, size and stock. The one-time migration `SinglePricePerProduct` set existing variants to their product's price.

The React admin console has the same tool as a tab (*Price Scraper*, between *Inventory Stock* and *Delivery Fees*). It
talks to `/api/v1/admin/scraper` (`Controllers/AdminScraperApiController.cs`), which calls the same use cases as the page
above, so the two cannot disagree about what can be applied. Every product of the store (each variant of a published product)
is a row, with its current price, a field for the source URL (paste the other shop's product page address, press Enter or
the tick) and the scraped price beside it. *Scrape price* and *Apply* work on one row, *Scrape all prices* and *Apply all
prices* on every row, and the tab shares reduction and increase fields between the two apply buttons.

*Schedule*, also in the tab, switches on an automatic daily scrape: at the chosen time of the shop's day (Cairo time) the server
reads every linked page by itself, one after the other, and the tab shows when it runs next and how the last run went. It only
reads: a price changes when an administrator applies it. The schedule is one database row; the timer is **Hangfire in its own
host, `src/LumaBeauty.Scheduler`**, not the site. That host must be running at the scheduled time. Every minute a recurring job
(`scraper-schedule-check`) reads the schedule and, when a run is due, claims it (one atomic update, so two looks or two hosts never
start the same moment) and enqueues the run as its own job (`ScraperJobs.RunAsync`, never retried). A run missed because the host
was down is made up only if it is back within an hour.

Run it with `dotnet run --project src/LumaBeauty.Scheduler` (http://localhost:5050; dashboard at `/hangfire`, reachable only from
the machine it runs on). It needs `ConnectionStrings:Default` (the API's database; with user-secrets it shares the API's store:
`dotnet user-secrets set "ConnectionStrings:Default" "..." --project src/LumaBeauty.Scheduler`) and keeps Hangfire's own tables in
the `HangFire` schema of that database, created on first start, so the login needs permission to create a schema and tables. Its
`Scraper` section should match the API's, and the browser (Chrome or Edge) must be installed on the scheduler's machine.

- A page is read by a plain request first and, when that finds no price, by a real Chrome or Edge, which has to be installed
  on the host (`Scraper:Browser:ExecutablePath` names one; with none installed only the plain request is used). The browser
  is there for shops that answer an automated plain request with an empty page or only show a price to a real browser
  (Carrefour Egypt answered a test probe that way); on the shops tried, both engines read the same price. A plain request
  gets 40 seconds in all (`Scraper:TimeoutSeconds`) and the browser 60 (`Scraper:Browser:TimeoutSeconds`); some shops hold
  the first byte for about ten seconds (Noon), so the budget covers DNS, connect, TLS, redirects and reading together.
- The host needs outbound HTTPS. Only public web addresses on ports 80 and 443 are fetched, never the server's own network
  (`DECISIONS.md` D-ADMIN-16).
- A shop that hides its prices from automated visitors (Jumia's Cloudflare check, for one) ends as "No price was found on
  that page" or "The shop refused the check"; no price is guessed. A price shown only to signed-in visitors, or for a chosen
  delivery area, is not found either.
- Settings are the `Scraper` section (`DEPLOYMENT.md` section 6).

### Shopping assistant (`/api/v1/chat`)

A floating button in the corner of the storefront opens a chat with a beauty advisor. Nobody signs in: a visitor agrees to a
short privacy notice, answers three skippable questions (skin type, main concern, budget), and talks. An external AI model,
called through `IAiChatClient`, decides what to say; the catalogue decides what is true.

| Request | Who | What it does |
|---|---|---|
| `GET config` | anyone | whether to show the assistant, the notice version, the limits, the budget ranges, and `enabled` — false while it is switched off **or** its provider cannot be used |
| `GET session` | the visitor's cookie | the answers saved for this visitor, or `{active:false}` (an expired, deleted or foreign session is the same answer) |
| `POST session` | anyone | records the consent and the answers; **201** and the `luma_chat` cookie for a new visitor, **200** for one answering again |
| `POST messages` | the visitor's cookie | one message in, one reply and the ids of the products to show out |
| `POST events` | the visitor's cookie | `product_click` or `add_to_cart` for a product **this visitor was shown**; anything else is ignored |
| `DELETE session` | the visitor's cookie | "delete my data": the session and everything recorded under it |

- **Any language the customer writes.** English, Modern Standard Arabic, Egyptian Arabic and a mix are all answered in
  kind; the profile lines and the latest message's script are the only customer-specific text the model receives.
- **The model cannot invent a product.** It has four read-only tools (`search_products`, `get_product_details`,
  `list_brands`, `show_products`); only products that are published and have an active variant in stock are ever
  returned, and a card appears only for an id the catalogue confirmed in that very turn. Prices, variants and ingredients
  are the stored ones — a missing ingredient list is reported as missing.
- **The budget is a ceiling.** The visitor's answer caps every search by default (`applied_budget_cap_egp` in the tool
  result); `show_products` reports the total and whether it fits, and the model may raise the cap only when the customer
  says so in the chat.
- **What is stored.** The answers as canonical codes, the consent time and notice version, counters, the recommended
  product ids, and clicks and bag additions — **no message and no answer**. A cookie holds a 43-character random secret;
  the database holds only its SHA-256. A visitor can erase their record, and everything is erased
  `Retention:ChatSessionDays` (90) days after the session started.
- **Limits** bound the cost: per message length and pace, per conversation, per visitor per day, per visitor per day of
  tokens, and for the whole deployment per day of tokens and dollars (`Chatbot:Limits`). A refusal says why — 429 with
  `Retry-After` for a pace or day limit, 409 for a conversation that is full, 503 while the assistant is off or the
  provider is unwell. A failed call still uses the place it took and is counted as failed usage.
- **Provider.** `Chatbot:Providers` in configuration: `OpenAiCompatible` (OpenAI, Gemini's compatibility endpoint,
  Mistral, Groq, Ollama, …) or `Anthropic`. The administrator picks a configured provider and a model on the settings
  page; the key and the address are secrets and cannot be read or changed there. A model without a price cannot be used
  while a spending limit is set, because the limit could not be enforced.
- **The old questionnaire is retired, not deleted.** `db/retire-beauty-assistant.sql` moves its tables to an archive
  schema when the operator decides to (DECISIONS D-CHAT-1); nothing in this version reads or writes them.
- **The figures** are Shopping assistant → Analytics: sessions, messages, the answers as counts, the products recommended
  and opened, and the model's tokens and cost. Aggregates only: nothing identifies a visitor.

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
