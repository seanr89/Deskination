# Deploying Deskination Booking API to Azure App Service & Supabase PostgreSQL

This guide covers everything required to run **`booking-api`** ([`src/services/booking-api/`](../src/services/booking-api/)) on **Azure App Service (Linux)** backed by **Supabase PostgreSQL**, integrated with **`desk-ui`** (Azure Static Web Apps) and **Firebase Authentication** (`officewho-53cec`).

---

## 1. Architecture Overview & Prerequisites

### Production Topology

```text
desk-ui (Azure Static Web Apps)
  ├── Firebase Auth (officewho-53cec) ──► Issues Firebase JWT ID tokens
  └── HTTPS + Bearer JWT ──► booking-api (.NET 10 on Azure App Service Linux)
                               ├── Outbound HTTPS ──► securetoken.google.com/officewho-53cec (JWKS)
                               └── Npgsql over TLS ──► Supabase PostgreSQL (Supavisor Pooler)
```

- **Firebase Auth (`booking-api`)**: `AddFirebaseAuthentication` in [`Auth/FirebaseAuthExtensions.cs`](../src/services/booking-api/Auth/FirebaseAuthExtensions.cs) validates Bearer JWTs via OIDC discovery against `https://securetoken.google.com/<Firebase__ProjectId>`. **No Firebase Admin SDK service-account JSON secret is required** on the API—only outbound HTTPS access from Azure App Service to Google's public JWKS/OIDC endpoints.
- **Database (`booking-api`)**: `AddDeskinationDatabase` in [`Data/DeskinationDbContext.cs`](../src/services/booking-api/Data/DeskinationDbContext.cs) strictly configures Npgsql (`UseNpgsql`) using `ConnectionStrings:DefaultConnection` and fails fast at startup if the connection string is missing or an unsupported `Database:Provider` is set.

### Prerequisites

- **Azure Subscription** and **Azure CLI (`az`)** (for provisioning App Service, Key Vault, and configuring app settings).
- **Supabase Project** (the **Pro** plan is strongly recommended for production; Free-tier projects pause after 7 days of inactivity and do not include Point-in-Time Recovery or network restrictions).
- **GitHub Repository Admin Access** (to configure Actions Secrets, Variables, and Environments).
- **Firebase Console Access** for project `officewho-53cec` (to authorize deployed frontend domains).

---

## 2. Supabase PostgreSQL Configuration

### Connection Mode & IPv4 vs. IPv6 (Critical)

Azure App Service outbound networking is **IPv4-only** by default. Supabase's Direct Connection (`db.<project-ref>.supabase.co:5432`) resolves to **IPv6 only** unless you purchase Supabase's IPv4 add-on. Using the Direct Connection without IPv4 support causes `Network is unreachable` failures on App Service.

Choose one of Supabase's **Supavisor** IPv4-compatible pooler endpoints instead:

| Mode | Host & Port | Username Format | `Database__AutoMigrate` | Best For |
| :--- | :--- | :--- | :--- | :--- |
| **Option A: Supavisor Session Pooler** *(Recommended for initial setup)* | `aws-0-<region>.pooler.supabase.com:5432` | `postgres.<project-ref>` | `true` (single instance) or `false` | Simple setup, EF Core startup migrations, prepared statements, and explicit transactions (`BookingsEndpoints`, `DesksEndpoints`, `UsersEndpoints`, `LocationsEndpoints`). |
| **Option B: Supavisor Transaction Pooler** *(High-concurrency runtime)* | `aws-0-<region>.pooler.supabase.com:6543` | `postgres.<project-ref>` | **`false` (Required)** | Scaling connection counts under load. Cannot run EF Core advisory-lock migrations cleanly and requires disabling Npgsql auto-prepare. |

> **Finding your exact pooler host:** In the Supabase Dashboard, click **Connect** → **Connection String** → **.NET / URI** and switch between **Session pooler** (`5432`) and **Transaction pooler** (`6543`). Copy the exact regional host (e.g., `aws-0-eu-west-2.pooler.supabase.com`) and pooler username (`postgres.<project-ref>`).

### Npgsql Connection String Templates

#### Option A: Supavisor Session Pooler (Port `5432`)

```text
Host=aws-0-<region>.pooler.supabase.com;Port=5432;Database=postgres;Username=postgres.<project-ref>;Password=<DB_PASSWORD>;SSL Mode=Require;Trust Server Certificate=true;Pooling=true;Maximum Pool Size=20;Timeout=30;Command Timeout=30;Keepalive=30;
```

#### Option B: Supavisor Transaction Pooler (Port `6543`)

Transaction mode multiplexes server connections across clients, so you **must** disable connection state resets and prepared statement caching (`No Reset On Close=true;Max Auto Prepare=0;`) to prevent PostgreSQL `42P05` (*prepared statement already exists*) errors:

```text
Host=aws-0-<region>.pooler.supabase.com;Port=6543;Database=postgres;Username=postgres.<project-ref>;Password=<DB_PASSWORD>;SSL Mode=Require;Trust Server Certificate=true;Pooling=true;Maximum Pool Size=20;No Reset On Close=true;Max Auto Prepare=0;Timeout=30;Command Timeout=30;Keepalive=30;
```

> **Hardening TLS Certificate Verification (Recommended for Production):**
> Instead of `Trust Server Certificate=true`, download the Supabase SSL root certificate (`prod-ca-2021.crt`) from **Project Settings → Database → SSL Configuration**, bundle or deploy it to App Service (e.g. `/home/site/wwwroot/certs/prod-ca-2021.crt`), and use:
> ```text
> SSL Mode=VerifyFull;Root Certificate=/home/site/wwwroot/certs/prod-ca-2021.crt;
> ```

### Securing the Supabase Data API & Row Level Security (Critical Security Step)

EF Core migrations create `Users`, `Locations`, `Desks`, `Bookings`, and `__EFMigrationsHistory` in the **`public`** schema. By default, Supabase exposes every table in `public` over the **PostgREST Data API** using the project's public `anon` key.

Because Deskination authenticates users via Firebase Auth and accesses PostgreSQL exclusively from `booking-api`, you **must lock down `public`** so nobody can read or mutate booking/user records through Supabase's REST API:

1. **Disable Data API Exposure (Recommended):**
   - In Supabase Dashboard → **Project Settings → Data API**, either toggle off **Enable Data API** completely, or remove `public` from **Exposed schemas**.
2. **Defense-in-Depth SQL Lockdown (Run in Supabase SQL Editor):**
   - Even if the Data API is disabled, enable Row Level Security (RLS) with no permissive policies on all EF Core tables and revoke `anon`/`authenticated` access:

```sql
-- Enable RLS with no policies (blocks all PostgREST anon/authenticated access;
-- the postgres role used by booking-api bypasses RLS by default).
ALTER TABLE IF EXISTS public."Users" ENABLE ROW LEVEL SECURITY;
ALTER TABLE IF EXISTS public."Locations" ENABLE ROW LEVEL SECURITY;
ALTER TABLE IF EXISTS public."Desks" ENABLE ROW LEVEL SECURITY;
ALTER TABLE IF EXISTS public."Bookings" ENABLE ROW LEVEL SECURITY;
ALTER TABLE IF EXISTS public."__EFMigrationsHistory" ENABLE ROW LEVEL SECURITY;

-- Revoke Data API role privileges on the public schema
REVOKE ALL ON ALL TABLES IN SCHEMA public FROM anon, authenticated;
REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM anon, authenticated;
REVOKE USAGE ON SCHEMA public FROM anon, authenticated;
```

### Network Restrictions & Backups (Supabase Pro+)

- **Network Restrictions**: If enabled under **Project Settings → Database → Network Restrictions**, add **all** IP addresses listed under your Azure App Service's **Networking → Outbound traffic → Outbound IP addresses** and **Additional outbound IP addresses** (App Service outbound IPs can change on SKU scaling or plan changes unless you use VNet Integration + a NAT Gateway).
- **Backups**: Verify daily automated backups and Point-in-Time Recovery (PITR) are enabled in **Database → Backups** before live usage.

---

## 3. Azure App Service Provisioning & Platform Settings

### Recommended App Service Plan & Runtime

- **OS**: **Linux**
- **App Service Plan SKU**: **Basic (`B1`)** or higher (avoid Free `F1`—it lacks Always On and custom domain TLS, and sleeps aggressively).
- **Runtime Stack**: **.NET 10 (`DOTNETCORE|10.0`)**.
  - *Container fallback*: If `.NET 10` is not yet listed as a native Linux runtime stack in your chosen Azure region, configure the Web App as a **Linux Container** using [`src/services/booking-api/Dockerfile`](../src/services/booking-api/Dockerfile) (which listens on `ASPNETCORE_HTTP_PORTS=8080`) and set `WEBSITES_PORT=8080`.

### Platform Configuration Checklist (Azure Portal → App Service → Settings)

| Setting Blade | Setting | Recommended Value & Notes |
| :--- | :--- | :--- |
| **Configuration → General settings** | **Always On** | **On** (prevents cold starts and repeated startup migration/seed checks). |
| **Configuration → General settings** | **HTTP version** | **2.0** |
| **Configuration → General settings** | **HTTPS Only** | **On** |
| **Configuration → General settings** | **Minimum Inbound TLS Version** | **1.2** (or **1.3**) |
| **Configuration → General settings** | **FTPS State** | **Disabled** |
| **Monitoring → Health check** | **Health check path** | `/api/health` (unauthenticated probe in [`Program.cs`](../src/services/booking-api/Program.cs) that runs `CanConnectAsync()` and returns `200` healthy or `503` unhealthy). |
| **API → CORS** | **Allowed Origins** | **Leave completely empty.** [`Program.cs`](../src/services/booking-api/Program.cs) configures ASP.NET Core CORS (`DeskUiClient`). Configuring CORS in both the Azure Portal blade and ASP.NET Core causes duplicate `Access-Control-Allow-Origin` headers and browser failures. |
| **Identity** | **System-assigned Managed Identity** | **On** (grant `Key Vault Secrets User` on your Azure Key Vault to reference secrets cleanly). |
| **Configuration → General settings** | **SCM Basic Auth Publishing Credentials** | **On** only while using `AZURE_WEBAPP_PUBLISH_PROFILE` in GitHub Actions; **Off** if you migrate the workflow to Azure OIDC (`azure/login@v2`). |

---

## 4. Application Settings & Secrets Reference

On **Azure App Service (Linux)**, nested JSON keys in [`appsettings.json`](../src/services/booking-api/appsettings.json) must use double underscores (`__`) in environment variable names.

### Core Settings

| App Setting / Secret | Required | Recommended Production Value | Notes & Code Reference |
| :--- | :--- | :--- | :--- |
| `ASPNETCORE_ENVIRONMENT` | **Yes** | `Production` | Disables `app.MapOpenApi()` (`/openapi/v1.json`) and enforces strict `ForwardedHeaders` trust boundaries in [`Program.cs`](../src/services/booking-api/Program.cs). |
| `ConnectionStrings__DefaultConnection` | **Yes** *(Secret)* | `@Microsoft.KeyVault(SecretUri=https://<vault>.vault.azure.net/secrets/supabase-connection-string/)` *(or raw Npgsql string)* | Read by `AddDeskinationDatabase` in [`Data/DeskinationDbContext.cs`](../src/services/booking-api/Data/DeskinationDbContext.cs). Alternatively, add under Azure **Connection strings** with name `DefaultConnection` and type **PostgreSQL**. |
| `Database__Provider` | Optional | `PostgreSQL` | Validated by `AddDeskinationDatabase` (`PostgreSQL`, `Postgres`, or `Npgsql`). |
| `Database__AutoMigrate` | **Yes** | `true` *(Session Pooler, 1 instance)* or `false` *(Transaction Pooler / >1 instance)* | Controls `ApplyDatabaseMigrationsAsync` in [`Data/DatabaseMigrationExtensions.cs`](../src/services/booking-api/Data/DatabaseMigrationExtensions.cs). |
| `Cors__AllowedOrigins` | **Yes** | `https://<your-swa>.azurestaticapps.net` | Comma- or semicolon-separated origins (no trailing slashes), parsed by `Program.ResolveCorsAllowedOrigins`. Add custom domains here too. |
| `Firebase__ProjectId` | **Yes** | `officewho-53cec` | Used by `AddFirebaseAuthentication` in [`Auth/FirebaseAuthExtensions.cs`](../src/services/booking-api/Auth/FirebaseAuthExtensions.cs) to derive Authority (`https://securetoken.google.com/<ProjectId>`) and Audience (`<ProjectId>`). |
| `Firebase__Issuer` | Optional | `https://securetoken.google.com/officewho-53cec` | Matches `appsettings.json` structure (note: `FirebaseAuthExtensions` currently derives `Authority` directly from `Firebase:ProjectId`). |
| `Firebase__Audience` | Optional | `officewho-53cec` | Matches `appsettings.json` structure. |
| `AllowedHosts` | Recommended | `<your-api>.azurewebsites.net` *(or semicolon-separated with custom API domain)* | Tightens `appsettings.json`'s `"*"` host filter against Host-header spoofing. |

### Bootstrap Owner, Proxy & Rate Limiting Settings

| App Setting | Required | Default in Code / `appsettings.json` | Production Guidance |
| :--- | :--- | :--- | :--- |
| `BootstrapOwner__Email` | Recommended | `seanrafferty89@gmail.com` | Set explicitly to your organization's platform owner email (`BootstrapOwnerOptions` in [`Auth/FirebaseAuthExtensions.cs`](../src/services/booking-api/Auth/FirebaseAuthExtensions.cs)). |
| `BootstrapOwner__Id` | Optional | `usr-owner-sean` | User ID created/upgraded on startup by `DeskinationSeeder.EnsureBootstrapOwnerAsync`. |
| `BootstrapOwner__Name` | Optional | `Sean Rafferty` | Display name for the bootstrap owner. |
| `BootstrapOwner__Department` | Optional | `Platform & Executive Leadership` | Department for the bootstrap owner. |
| `BootstrapOwner__JobTitle` | Optional | `Platform Owner` | Job title for the bootstrap owner. |
| `BootstrapOwner__AvatarColor` | Optional | `bg-slate-900` | Tailwind avatar color class for the bootstrap owner. |
| `ForwardedHeaders__ForwardLimit` | Optional | `1` | Set to `1` for Azure App Service alone, or `2` if fronted by Azure Front Door / Cloudflare (`Program.ConfigureForwardedHeaders`). |
| `ForwardedHeaders__KnownIPNetworks` | Optional | `[]` | In `Production`, `Program.ConfigureForwardedHeaders` only trusts loopback + explicitly configured `KnownProxies` / `KnownIPNetworks`. For unauthenticated IP-based rate-limiting partitions (`RateLimitingExtensions.ResolveCallerPartitionKey`) to see client IPs behind Azure's reverse proxy, configure Azure App Service proxy CIDRs or `KnownProxies` if App Service forwards across non-loopback hops. |
| `ForwardedHeaders__KnownProxies` | Optional | `[]` | Comma/semicolon-separated proxy IPs trusted for `X-Forwarded-For` / `X-Forwarded-Proto`. |
| `RateLimiting__Global__PermitLimit` | Optional | `300` | Requests per `WindowSeconds` per authenticated user (or IP if anonymous) in [`Auth/RateLimitingExtensions.cs`](../src/services/booking-api/Auth/RateLimitingExtensions.cs). |
| `RateLimiting__Global__WindowSeconds` | Optional | `60` | Fixed window duration in seconds. |
| `RateLimiting__BookingMutations__PermitLimit` | Optional | `30` | Stricter limit for booking `POST`/`PUT`/`DELETE` routes. |
| `RateLimiting__BookingMutations__WindowSeconds` | Optional | `60` | Fixed window duration in seconds. |
| `RateLimiting__SearchQueries__PermitLimit` | Optional | `120` | Limit for `GET /api/bookings` and `GET /api/workspace/analytics`. |
| `RateLimiting__SearchQueries__WindowSeconds` | Optional | `60` | Fixed window duration in seconds. |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | Optional *(Secret)* | *(unset)* | Recommended for Azure Monitor / Application Insights telemetry. |

### Azure CLI Example for Configuring App Settings

```bash
RESOURCE_GROUP="rg-deskination-prod"
WEBAPP_NAME="<your-booking-api-webapp>"

az webapp config appsettings set \
  --resource-group "$RESOURCE_GROUP" \
  --name "$WEBAPP_NAME" \
  --settings \
    ASPNETCORE_ENVIRONMENT="Production" \
    Database__Provider="PostgreSQL" \
    Database__AutoMigrate="true" \
    Cors__AllowedOrigins="https://<your-swa>.azurestaticapps.net" \
    Firebase__ProjectId="officewho-53cec" \
    Firebase__Issuer="https://securetoken.google.com/officewho-53cec" \
    Firebase__Audience="officewho-53cec" \
    AllowedHosts="${WEBAPP_NAME}.azurewebsites.net" \
    ConnectionStrings__DefaultConnection="@Microsoft.KeyVault(SecretUri=https://<your-vault>.vault.azure.net/secrets/supabase-connection-string/)"
```

---

## 5. GitHub Actions Secrets, Variables & CI/CD Setup

Deployments are automated by [`.github/workflows/deploy-booking-api.yml`](../.github/workflows/deploy-booking-api.yml) (backend) and [`.github/workflows/deploy-desk-ui.yml`](../.github/workflows/deploy-desk-ui.yml) (frontend).

> [!WARNING]
> **Check Workflow Branch Triggers Before Adding Secrets!**
> Currently, `branches: [main]` is **commented out** in both [`.github/workflows/deploy-booking-api.yml`](../.github/workflows/deploy-booking-api.yml#L4-L6) and [`.github/workflows/deploy-desk-ui.yml`](../.github/workflows/deploy-desk-ui.yml#L4-L8). Once you add the Azure secrets below, pushing to **any** branch touching the watched paths (or any push for `deploy-desk-ui.yml`) will deploy to production unless you uncomment the `branches: ["main"]` filter first.

### GitHub Repository Configuration (**Settings → Secrets and variables → Actions**)

#### Backend (`deploy-booking-api.yml`)

| Kind | Name | Value / Source |
| :--- | :--- | :--- |
| **Secret** | `AZURE_WEBAPP_PUBLISH_PROFILE` | XML publish profile downloaded from **Azure Portal → App Service → Overview → Download publish profile** (requires SCM Basic Auth enabled). |
| **Variable** *(or Secret)* | `AZURE_WEBAPP_NAME` | Exact name of your Azure App Service Web App (e.g., `deskination-booking-api`). |
| **Secret** *(Optional)* | `SUPABASE_MIGRATION_CONNECTION_STRING` | Supavisor **Session Pooler (`5432`)** connection string if you add a CI migration step before deployment (when `Database__AutoMigrate=false`). |

#### Frontend (`deploy-desk-ui.yml`)

| Kind | Name | Value / Source |
| :--- | :--- | :--- |
| **Secret** | `AZURE_STATIC_WEB_APPS_API_TOKEN` | Deployment token from the Azure Static Web App resource. |
| **Variable** *(or Secret)* | `VITE_API_BASE_URL` | Public HTTPS URL of your App Service API (e.g., `https://<your-api>.azurewebsites.net`, no trailing slash). |
| **Secret** | `VITE_FIREBASE_API_KEY` | Firebase Web App config (`officewho-53cec`). |
| **Secret** | `VITE_FIREBASE_AUTH_DOMAIN` | `officewho-53cec.firebaseapp.com` |
| **Secret** | `VITE_FIREBASE_PROJECT_ID` | `officewho-53cec` |
| **Secret** | `VITE_FIREBASE_STORAGE_BUCKET` | Firebase Web App config (`officewho-53cec`). |
| **Secret** | `VITE_FIREBASE_MESSAGING_SENDER_ID` | Firebase Web App config (`officewho-53cec`). |
| **Secret** | `VITE_FIREBASE_APP_ID` | Firebase Web App config (`officewho-53cec`). |
| **Secret** *(Optional)* | `VITE_FIREBASE_MEASUREMENT_ID` | Firebase Analytics measurement ID, if enabled. |

### Recommended CI/CD Enhancements

1. **GitHub Environments**: Create a `production` environment in GitHub scoped to `main` (with optional required reviewers) and bind `deploy` jobs to `environment: production`.
2. **OIDC Authentication (Recommended over Publish Profile)**: Replace `AZURE_WEBAPP_PUBLISH_PROFILE` with `azure/login@v2` using Entra ID Federated Credentials so you can disable **SCM Basic Auth** on the App Service.

---

## 6. Database Migrations Strategy (Supabase + EF Core)

Two migration files currently exist under [`src/services/booking-api/Data/Migrations/`](../src/services/booking-api/Data/Migrations/):
- `20261123205829_InitialCreate`
- `20261205150637_OptimizeIndexesAndJsonbFloors`

Choose one of the following rollout strategies:

### Strategy A: Automatic Startup Migrations (Simplest)

- Use the **Supavisor Session Pooler (port `5432`)**.
- Keep App Service scaled to **1 instance**.
- Set `Database__AutoMigrate=true`.
- On startup, `DatabaseMigrationExtensions.ApplyDatabaseMigrationsAsync` applies any pending migrations before `DeskinationSeeder.EnsureSeededAsync` runs.

### Strategy B: Out-of-Band Migrations (Recommended for Production / Transaction Pooler / Multi-Instance)

- Set `Database__AutoMigrate=false` on Azure App Service.
- Apply migrations before deploying new API binaries using the **Session Pooler (`5432`)** connection string:

  ```bash
  # Option 1: Apply directly with EF Core CLI (from repository root)
  ConnectionStrings__DefaultConnection="Host=aws-0-<region>.pooler.supabase.com;Port=5432;Database=postgres;Username=postgres.<project-ref>;Password=<DB_PASSWORD>;SSL Mode=Require;Trust Server Certificate=true;" \
    make db-migrate

  # Option 2: Generate an idempotent SQL script and run it in Supabase SQL Editor
  make db-migration-script > migrations.sql
  ```

---

## 7. Firebase Auth Integration Checklist (`officewho-53cec`)

1. Open **Firebase Console → Project `officewho-53cec` → Authentication → Settings → Authorized domains**.
2. Add your deployed `desk-ui` domain(s):
   - `<your-swa>.azurestaticapps.net`
   - Any custom frontend domain (e.g., `deskination.yourcompany.com`)
3. Confirm **Email/Password** sign-in is enabled under **Sign-in method**.
4. Confirm Azure App Service can reach `https://securetoken.google.com/officewho-53cec/.well-known/openid-configuration` (default App Service outbound HTTPS allows this unless locked down with an outbound firewall/VNet NSG).

---

## 8. Codebase Hardening Recommendations Before Production Go-Live

Before opening the deployed environment to real users, review these behaviors currently present in the codebase:

1. **Uncomment Branch Filters in Deployment Workflows**:
   - Restore `branches: [main]` in [`.github/workflows/deploy-booking-api.yml`](../.github/workflows/deploy-booking-api.yml#L4-L6) and [`.github/workflows/deploy-desk-ui.yml`](../.github/workflows/deploy-desk-ui.yml#L4-L8) so feature-branch pushes do not deploy to Azure.
2. **Gate Demo Data Seeding & Destructive Workspace Reset**:
   - [`Program.cs`](../src/services/booking-api/Program.cs#L41) calls `DeskinationSeeder.EnsureSeededAsync(app.Services)` unconditionally on startup. If any of `Users`, `Locations`, `Desks`, or `Bookings` are empty, it inserts fictional `@acme-corp.internal` users, London/Belfast/Dubai demo offices, desks, and historical bookings.
   - [`Auth/FirebaseAuthExtensions.cs`](../src/services/booking-api/Auth/FirebaseAuthExtensions.cs#L86) hardcodes `DefaultAdminEmail = "elena.rostova@acme-corp.internal"` as an admin fallback.
   - `POST /api/workspace/reset` in [`Endpoints/WorkspaceEndpoints.cs`](../src/services/booking-api/Endpoints/WorkspaceEndpoints.cs#L172-L179) deletes **all** rows in `Bookings`, `Desks`, `Locations`, and `Users` and reseeds demo data when invoked by any `Admin`.
   - **Action**: Gate demo seeding and `/api/workspace/reset` behind an explicit configuration flag (e.g., `Database:SeedDemoData=false` in `Production`) while keeping `EnsureBootstrapOwnerAsync`, and remove the hardcoded demo admin email before onboarding real users.
3. **Remove the Local Dev Connection String from `appsettings.json`**:
   - [`src/services/booking-api/appsettings.json`](../src/services/booking-api/appsettings.json#L50-L52) currently includes a `localhost:5432` fallback `DefaultConnection`. Move it exclusively to [`appsettings.Development.json`](../src/services/booking-api/appsettings.Development.json) so Production fails fast if the Azure App Service connection string is misconfigured.
4. **Add Transient Error Retries for WAN Database Calls**:
   - Connections from Azure App Service to Supabase traverse the public internet (or cross-cloud regions). Consider adding `npgsql.EnableRetryOnFailure(...)` in [`Data/DeskinationDbContext.cs`](../src/services/booking-api/Data/DeskinationDbContext.cs) and wrapping explicit `BeginTransactionAsync` blocks in `db.Database.CreateExecutionStrategy().ExecuteAsync(...)`.
5. **Plan for Multi-Instance Scaling**:
   - Rate limiting in [`Auth/RateLimitingExtensions.cs`](../src/services/booking-api/Auth/RateLimitingExtensions.cs) uses in-memory `FixedWindowRateLimiter` partitions per instance, and startup migrations lack a distributed lock when `Database__AutoMigrate=true`. If scaling past 1 instance, set `Database__AutoMigrate=false` and consider distributed rate limiting (e.g., Redis) if strict global quotas are needed.

---

## 9. Post-Deployment Verification & Troubleshooting

### Smoke Tests

Replace `<API_URL>` (`https://<your-api>.azurewebsites.net`) and `<SWA_ORIGIN>` (`https://<your-swa>.azurestaticapps.net`):

1. **Unauthenticated Health Check** (expects `200 OK` and `"databaseConnected": true`):
   ```bash
   curl -i "<API_URL>/api/health"
   ```
2. **Verify OpenAPI Is Disabled in Production** (expects `404 Not Found`):
   ```bash
   curl -i "<API_URL>/openapi/v1.json"
   ```
3. **CORS Preflight Check** (expects `Access-Control-Allow-Origin: <SWA_ORIGIN>`):
   ```bash
   curl -i -X OPTIONS "<API_URL>/api/locations" \
     -H "Origin: <SWA_ORIGIN>" \
     -H "Access-Control-Request-Method: GET" \
     -H "Access-Control-Request-Headers: authorization,content-type"
   ```
4. **Authenticated Admin Diagnostics Check** (pass a Firebase ID token from your Owner/Admin login; verify `environment: "Production"`, `databaseProvider: "Npgsql.EntityFrameworkCore.PostgreSQL"`, `databaseConnected: true`):
   ```bash
   curl -i "<API_URL>/api/diagnostics" \
     -H "Authorization: Bearer <FIREBASE_ID_TOKEN>"
   ```
5. **Supabase Security Verification**:
   - Confirm a request to `https://<project-ref>.supabase.co/rest/v1/Users` with your Supabase `anon` key returns `404`/`401`/empty blocked response rather than user emails or booking rows.

### Common Issues & Fixes

| Symptom | Likely Cause | Fix |
| :--- | :--- | :--- |
| App fails to start or `/api/health` returns `503` with `Network is unreachable` | Using Supabase Direct Connection (`db.<ref>.supabase.co:5432`), which is IPv6-only, from IPv4-only Azure App Service. | Switch `ConnectionStrings__DefaultConnection` to the **Supavisor Pooler** (`aws-0-<region>.pooler.supabase.com`) on port `5432` or `6543`. |
| Postgres error `42P05: prepared statement "..." already exists` | Using Supavisor Transaction Pooler (`6543`) without disabling Npgsql prepared statement reuse. | Add `No Reset On Close=true;Max Auto Prepare=0;` to the connection string and set `Database__AutoMigrate=false`. |
| SSL/TLS handshake failure connecting to Supabase | Missing `SSL Mode=Require` or untrusted root certificate chain. | Add `SSL Mode=Require;Trust Server Certificate=true;` (or configure `SSL Mode=VerifyFull;Root Certificate=...` with `prod-ca-2021.crt`). |
| Browser reports missing or duplicate `Access-Control-Allow-Origin` header | `Cors__AllowedOrigins` missing the SWA URL (or has a trailing `/`), **or** Azure Portal CORS blade is also populated. | Set `Cors__AllowedOrigins` to exact origins without trailing slashes and leave the Azure Portal **CORS** blade empty. |
| All authenticated API calls return `401 Unauthorized` | `Firebase__ProjectId` mismatch, expired token, or App Service cannot reach `securetoken.google.com`. | Verify `Firebase__ProjectId=officewho-53cec` matches `VITE_FIREBASE_PROJECT_ID` in `desk-ui`, and verify outbound HTTPS is allowed. |
| `System.InvalidOperationException: PostgreSQL connection string 'ConnectionStrings:DefaultConnection' is required.` | Missing/misnamed connection string in Azure App Service Configuration. | Verify `ConnectionStrings__DefaultConnection` (double underscore) or Connection String slot `DefaultConnection` is saved and App Service restarted. |
