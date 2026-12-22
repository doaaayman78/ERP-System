# Suppliers Module — What Was Built and How to Test It

This document covers the Suppliers backend (ASP.NET Core) and the Suppliers
screen added to the React frontend, built against your existing `ERP-System`
project and SRS (`ERP_Use_Case_Descriptions.docx`, use cases UC-32 to UC-46
and UC-95).

> I don't have .NET, PostgreSQL or Docker available in the environment I
> worked in, so I couldn't run `dotnet build` / `dotnet test` myself. The
> code follows your existing repository's exact patterns (same connection
> handling, same validation/exception style, same DI registration style) so
> it should compile and run as-is, but please run the build/test steps below
> as the real verification pass. The React side *was* actually built with
> Vite and type-checked in my environment — see "Frontend verification".

## 1. What already existed

Your database (`database/schema.sql`) already had full support for
suppliers: `party.business_entities`, `party.entity_roles`,
`party.supplier_profiles`, `party.supplier_representatives`,
`catalog.supplier_products`, and the views `finance.v_supplier_balance` /
`finance.v_supplier_statement`. There was **no backend module and no
frontend screen** using any of it yet — `SuppliersController` and
`SuppliersPage` did not exist. The "Suppliers" item in the sidebar
(`Procurement` group) was already in the UI but pointed at nothing; clicking
it just showed the generic role dashboard.

## 2. Backend — new Suppliers microservice (ASP.NET Core)

Added, following the same layering as your Catalog/Inventory/Sales modules
(Controller → Application interface/DTOs → Infrastructure repository using
raw ADO.NET over the shared `ErpDbContext` connection, inside explicit
transactions for writes):

| Layer | File |
|---|---|
| Application | `ERP.Application/Party/Suppliers/SupplierDtos.cs` |
| Application | `ERP.Application/Party/Suppliers/ISupplierRepository.cs` |
| Infrastructure | `ERP.Infrastructure/Party/Suppliers/SupplierRepository.cs` |
| Api | `ERP.Api/Controllers/SuppliersController.cs` |

Wired into DI in `ERP.Infrastructure/DependencyInjection.cs`
(`services.AddScoped<ISupplierRepository, SupplierRepository>();`).

### Endpoints (base route `api/v1/suppliers`)

| Method & route | Use case(s) | What it does |
|---|---|---|
| `GET /` | UC-34, UC-35 | List suppliers; `search`, `status`, `includeInactive`, `limit`, `offset` query params |
| `GET /{id}` | UC-34 | Full supplier profile + computed balance |
| `POST /` | UC-32 | Create a supplier (business entity + `SUPPLIER` role + supplier profile, optional `CUSTOMER` role for UC-56) |
| `PUT /{id}` | UC-33 | Edit contact/status fields; linked transactions are untouched (no deletes, only updates) |
| `PUT /{id}/credit-limit` | UC-36 | Set the permitted outstanding credit |
| `PUT /{id}/payment-terms` | UC-37 | Set the agreed payment period (days) |
| `GET /{id}/balance` | UC-45, UC-95 | Outstanding balance from `finance.v_supplier_balance` |
| `GET /{id}/transactions` | UC-46 | Posted payment history from `finance.v_supplier_statement` |

`UpsertProductSupplier` / `GetProductSuppliers` (UC for supplier↔product
links) already existed in `ProductManagementController` — not duplicated
here.

**Known scope limit:** `finance.v_supplier_balance` only sums *posted
payments* (it's a view that already existed in your schema). Once a
Procurement module records purchase invoices, the balance view should be
extended to net invoice totals against payments for a true "amount owed"
figure. I did not change that view, to avoid touching schema/behavior
outside the Suppliers module's scope.

Validation and error mapping follow your existing convention exactly:
`ArgumentException` → 400, `KeyNotFoundException` → 404,
`InvalidOperationException`/`DbException` → 409, anything else → 500
via `Problem()`.

### Tests added

- `backend/tests/ERP.UnitTests/SupplierDtoTests.cs` — DTO default-value
  tests (no DB needed).
- `backend/tests/ERP.IntegrationTests/SuppliersApiTests.cs` — real HTTP
  tests via `WebApplicationFactory<Program>` against a live Postgres
  (create → read → update credit limit → balance → transactions → search;
  plus two negative cases). Added `public partial class Program { }` to
  `ERP.Api/Program.cs` so the test project can reference it, and added the
  `Microsoft.AspNetCore.Mvc.Testing` package to
  `ERP.IntegrationTests.csproj`.

## 3. Frontend — Suppliers screen (React + TypeScript)

- `frontend-react/src/services/api.ts` — added `Supplier*` types and
  `getSuppliers`, `getSupplier`, `createSupplier`, `updateSupplier`,
  `setSupplierCreditLimit`, `setSupplierPaymentTerms`, `getSupplierBalance`,
  `getSupplierTransactions`, following the exact same `request()` /
  `queryString()` helpers already used for Warehouses/Catalog/Sales.
- `frontend-react/src/features/procurement/SuppliersPage.tsx` — new page:
  directory list (search, status filter, include-inactive toggle, metrics:
  total/active/blocked/total balance), an inline "add supplier" form, and a
  supplier detail view with two tabs — **Overview** (edit contact info and
  status, plus a credit-limit/payment-terms form) and **Transactions**
  (payment statement table).
- `frontend-react/src/features/procurement/procurement.css` — styling,
  mirrors `inventory.css` class-for-class (`supplier-*` instead of
  `inventory-*`) so it matches the rest of the app visually.
- `frontend-react/src/main.tsx` — imported `SuppliersPage` and wired the
  existing "Suppliers" sidebar item (Procurement group) to render it,
  the same way "Inventory", "Products & Catalog" and "Sales & Invoices"
  already render their pages.

### Frontend verification (actually run, not just written)

I installed dependencies and ran these in the sandbox:

```bash
cd frontend-react
npm install
npx tsc --noEmit -p tsconfig.json   # type-check
npx vite build                       # production build
```

Result: `npx vite build` **succeeds** (`✓ built in ~400ms`, emits
`dist/index.html`, `dist/assets/*.css`, `dist/assets/*.js`). `tsc --noEmit`
reports pre-existing errors in `auth.ts`, `SalesOrdersPage.tsx`, and
duplicate-key warnings inside the Arabic translation dictionary in
`main.tsx` — I confirmed by diffing against your original uploaded zip that
all of these predate my changes (49 errors before, 49 after; none in the
new Suppliers files). Vite only transpiles (it doesn't type-check), which
is why `vite build`/`npm run dev` still work. I did **not** fix those
pre-existing issues since you only asked for the Suppliers work, but flagging
them here so you're aware.

## 4. How to test it

### Step A — Backend only (no frontend involved)

1. **Start Postgres with your schema.**
   ```powershell
   Copy-Item .env.example .env
   # edit .env: set POSTGRES_PASSWORD and ConnectionStrings__Erp
   docker compose up -d postgres
   ```
2. **Run the API** with the `Database:*` keys the code reads
   (`ERP.Infrastructure/DependencyInjection.cs` requires `Database:Host`,
   `Database:Port`, `Database:Name`, `Database:Username`, `Database:Password`
   — note this is a different config section than the `ConnectionStrings__Erp`
   key used in your docs; both exist in the repo today, pick the one your
   `Program.cs`/DI actually reads, which is `Database:*`):
   ```powershell
   cd backend/src/ERP.Api
   $env:Database__Host="localhost"
   $env:Database__Port="5432"
   $env:Database__Name="erp"
   $env:Database__Username="erp_app"
   $env:Database__Password="<your .env password>"
   dotnet run
   ```
3. **Smoke test with curl/Postman** (adjust the port from the console output):
   ```bash
   curl -X POST http://localhost:5000/api/v1/suppliers \
     -H "Content-Type: application/json" \
     -d '{"entityType":"ORGANIZATION","legalName":"Global Supplier Co","creditLimit":50000,"paymentTermsDays":45}'

   curl http://localhost:5000/api/v1/suppliers
   curl http://localhost:5000/api/v1/suppliers/1
   curl -X PUT http://localhost:5000/api/v1/suppliers/1/credit-limit \
     -H "Content-Type: application/json" -d '{"creditLimit":75000}'
   curl http://localhost:5000/api/v1/suppliers/1/balance
   curl http://localhost:5000/api/v1/suppliers/1/transactions
   ```
   Confirm: 201 on create, the new supplier appears in the list and by id,
   the credit limit update returns 204 and is reflected on the next GET,
   and a bad request (e.g. blank `legalName`) returns 400.
4. **Run the automated tests** against that same database:
   ```powershell
   $env:Database__Password="<your .env password>"   # used by the integration tests too
   cd backend
   dotnet test tests/ERP.UnitTests
   dotnet test tests/ERP.IntegrationTests
   ```
   Use a disposable/test database for `ERP.IntegrationTests` if you don't
   want test rows mixed into real data — it only inserts, it doesn't drop
   anything.

### Step B — Backend + Frontend together

1. Keep the API running from Step A (note its URL, e.g. `https://localhost:7001`).
2. Point the React app at it and run it in dev mode:
   ```powershell
   cd frontend-react
   # create/update .env.local
   echo "VITE_API_BASE_URL=https://localhost:7001/api" > .env.local
   npm install
   npm run dev
   ```
   or via Docker (`docker compose up --build -d postgres frontend-dev`), as
   long as `VITE_API_BASE_URL` points at the running API.
3. In the browser: log in (any seeded demo account), open **Procurement →
   Suppliers**, and check:
   - The directory loads (empty state is fine on a fresh DB) and the
     metrics tiles update.
   - "+ New supplier" creates a record and it appears in the list.
   - Search and the status filter narrow the list.
   - Opening a supplier shows its Overview tab; editing a field and
     saving updates the record (reload to confirm persistence).
   - Updating credit limit / payment terms on that tab reflects immediately
     and shows up in the directory table.
   - The Transactions tab loads (empty until a payment is recorded against
     that supplier through `finance.payments`).
4. Watch the browser Network tab / API console for any 4xx/5xx — those
   point at either a missing field or a DB constraint (e.g. a duplicate
   supplier code), both of which the UI surfaces as an inline message.

## 5. Files touched

```
backend/src/ERP.Application/Party/Suppliers/SupplierDtos.cs          (new)
backend/src/ERP.Application/Party/Suppliers/ISupplierRepository.cs   (new)
backend/src/ERP.Infrastructure/Party/Suppliers/SupplierRepository.cs (new)
backend/src/ERP.Api/Controllers/SuppliersController.cs               (new)
backend/src/ERP.Infrastructure/DependencyInjection.cs                (edited: registered ISupplierRepository)
backend/src/ERP.Api/Program.cs                                       (edited: exposed `partial class Program` for tests)
backend/tests/ERP.UnitTests/SupplierDtoTests.cs                      (new)
backend/tests/ERP.IntegrationTests/SuppliersApiTests.cs              (new)
backend/tests/ERP.IntegrationTests/ERP.IntegrationTests.csproj       (edited: added Microsoft.AspNetCore.Mvc.Testing)
frontend-react/src/services/api.ts                                   (edited: added Supplier API client functions/types)
frontend-react/src/features/procurement/SuppliersPage.tsx            (new)
frontend-react/src/features/procurement/procurement.css              (new)
frontend-react/src/main.tsx                                          (edited: wired "Suppliers" nav item to SuppliersPage)
```
