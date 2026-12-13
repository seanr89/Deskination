# Deploying Deskination UI (`desk-ui`) & Configuring Firebase

This guide explains why the **`Firebase Configuration Required`** message appears on a deployed instance of `desk-ui`, what environment variables are required, and how to configure, build, and deploy [`src/clients/desk-ui/`](../src/clients/desk-ui/) cleanly.

---

## 1. Why You Are Seeing "Firebase Configuration Required"

```text
Firebase Configuration Required
No VITE_FIREBASE_* credentials were detected in your environment. Configure your Firebase project settings below to sign in.
```

Because `desk-ui` is a **Vite** static single-page application (SPA), `import.meta.env.VITE_*` variables are **statically inlined into the JavaScript bundle at build time (`vite build`)**—they are **not** read from server environment variables at runtime.

In [`src/clients/desk-ui/src/config/firebase.ts`](../src/clients/desk-ui/src/config/firebase.ts), `resolveFirebaseConfig()` requires **all four** of the following build-time variables to be non-empty:

1. `VITE_FIREBASE_API_KEY`
2. `VITE_FIREBASE_AUTH_DOMAIN`
3. `VITE_FIREBASE_PROJECT_ID`
4. `VITE_FIREBASE_APP_ID`

If **any one** of those four variables is missing or empty when `vite build` runs, the deployed bundle has no embedded Firebase configuration and falls back to the runtime configuration prompt.

> [!NOTE]
> - Configuring settings in **Azure Static Web Apps → Environment variables / Application settings** in the Azure Portal does **not** inject `VITE_*` variables into the frontend bundle (those settings only apply to Azure Functions API backends). They must be provided **when Vite builds** (for example, via GitHub Actions Secrets/Variables or a `.env.production.local` file for manual builds).
> - Entering values into the in-app **Firebase Config** panel only stores them in your current browser's `localStorage` (`deskination_firebase_config_v1`) as a local fallback—it will not fix the deployment for other users or browsers.

---

## 2. Required & Optional Environment Variables

### Getting Your Firebase Web App Credentials

1. Open the [Firebase Console](https://console.firebase.google.com/) and select project **`officewho-53cec`**.
2. Go to **Project settings** (gear icon) → **General** → **Your apps**.
3. Select your **Web app** (or click **Add app → Web (`</>`)** if one does not exist yet).
4. Under **SDK setup and configuration**, copy the values from the `firebaseConfig` object.

### Environment Variable Reference

| Variable | Required | Firebase Config Field / Example | Notes |
| :--- | :--- | :--- | :--- |
| `VITE_FIREBASE_API_KEY` | **Yes** | `apiKey` (e.g. `AIzaSy...`) | Required by `resolveFirebaseConfig()`. |
| `VITE_FIREBASE_AUTH_DOMAIN` | **Yes** | `authDomain` (e.g. `officewho-53cec.firebaseapp.com`) | Required by `resolveFirebaseConfig()`. |
| `VITE_FIREBASE_PROJECT_ID` | **Yes** | `projectId` (`officewho-53cec`) | Must match `Firebase__ProjectId` on `booking-api`. |
| `VITE_FIREBASE_APP_ID` | **Yes** | `appId` (e.g. `1:1234567890:web:abcdef...`) | Required by `resolveFirebaseConfig()`. |
| `VITE_API_BASE_URL` | **Yes (Prod)** | `https://<your-booking-api>.azurewebsites.net` | Base URL of `booking-api` (no trailing slash). Defaults to `http://localhost:8080` if omitted. |
| `VITE_FIREBASE_STORAGE_BUCKET` | Optional | `storageBucket` (e.g. `officewho-53cec.firebasestorage.app`) | Passed to `initializeApp()` if provided. |
| `VITE_FIREBASE_MESSAGING_SENDER_ID` | Optional | `messagingSenderId` (e.g. `1234567890`) | Passed to `initializeApp()` if provided. |
| `VITE_FIREBASE_MEASUREMENT_ID` | Optional | `measurementId` (e.g. `G-XXXXXXXXXX`) | Optional Firebase Analytics ID. |
| `VITE_FIREBASE_USE_AUTH_EMULATOR` | Dev Only | `false` | Leave unset or `false` in production. |
| `VITE_FIREBASE_AUTH_EMULATOR_URL` | Dev Only | `http://localhost:9099` | Only used when `VITE_FIREBASE_USE_AUTH_EMULATOR="true"`. |

> [!TIP]
> Firebase Web SDK config values (`apiKey`, `authDomain`, `projectId`, `appId`) are public client identifiers—Vite intentionally embeds them into the compiled browser bundle. Authentication security is enforced by Firebase Authorized Domains and server-side JWT validation in `booking-api`.

---

## 3. Firebase Console & Backend Prerequisites

Before users can sign in on the deployed site, verify these two external settings:

### A. Firebase Console (`officewho-53cec`)
1. Go to **Authentication → Sign-in method** and ensure **Email/Password** is enabled.
2. Go to **Authentication → Settings → Authorized domains** and add your deployed UI hostname(s):
   - `<your-app>.azurestaticapps.net`
   - Any custom domain (e.g. `deskination.yourcompany.com`)

### B. Booking API CORS (`booking-api`)
Ensure `Cors__AllowedOrigins` on your deployed `booking-api` includes the exact frontend origin (with `https://` and **no trailing slash**), e.g.:
```text
https://<your-app>.azurestaticapps.net
```
See [`docs/azure-supabase-deployment.md`](./azure-supabase-deployment.md) for full backend deployment details.

---

## 4. Deploying via GitHub Actions (Azure Static Web Apps)

The repository already includes [`.github/workflows/deploy-desk-ui.yml`](../.github/workflows/deploy-desk-ui.yml), which builds `src/clients/desk-ui` and uploads `dist/` (including [`public/staticwebapp.config.json`](../src/clients/desk-ui/public/staticwebapp.config.json) for SPA routing and security headers) to Azure Static Web Apps.

### Option A: Automated Script via GitHub CLI (Recommended)

Use [`scripts/sync-ui-deploy-config.sh`](../scripts/sync-ui-deploy-config.sh) and its placeholder template [`scripts/ui-deploy.env.example`](../scripts/ui-deploy.env.example) to create or update all GitHub Actions Secrets & Variables in one step (requires [`gh`](https://cli.github.com/) logged in via `gh auth login`):

```bash
# 1. Generate a gitignored local env file with placeholder records
./scripts/sync-ui-deploy-config.sh --init

# 2. Edit src/clients/desk-ui/.env.production.local with your real Firebase & Azure values

# 3. Validate and preview what will be created/updated (no changes made)
./scripts/sync-ui-deploy-config.sh --dry-run

# 4. Create/update GitHub Secrets & Variables and trigger a fresh UI deploy
./scripts/sync-ui-deploy-config.sh --trigger-deploy
```

Useful flags:
- `--skip-swa-token` — skip updating `AZURE_STATIC_WEB_APPS_API_TOKEN` if it is already configured.
- `--gh-env production` — target a specific GitHub Actions Environment instead of repository-level secrets/variables.
- `--allow-placeholders` — allow seeding `REPLACE_ME_*` placeholder records into GitHub (disabled by default to prevent accidental placeholder deploys).

### Option B: Manual Setup in GitHub UI

In your GitHub repository, navigate to **Settings → Secrets and variables → Actions**:

1. Under the **Secrets** tab, add:
   - `AZURE_STATIC_WEB_APPS_API_TOKEN` — Deployment token from **Azure Portal → Static Web App → Overview → Manage deployment token**
   - `VITE_FIREBASE_API_KEY`
   - `VITE_FIREBASE_AUTH_DOMAIN`
   - `VITE_FIREBASE_PROJECT_ID`
   - `VITE_FIREBASE_APP_ID`
   - `VITE_FIREBASE_STORAGE_BUCKET` *(optional)*
   - `VITE_FIREBASE_MESSAGING_SENDER_ID` *(optional)*
   - `VITE_FIREBASE_MEASUREMENT_ID` *(optional)*
2. Under the **Variables** tab (or Secrets), add:
   - `VITE_API_BASE_URL` — e.g. `https://<your-booking-api>.azurewebsites.net` (no trailing slash)

### Step 2: Trigger a Fresh Build & Deploy

Adding secrets does **not** retroactively update an already-built deployment. Trigger a new build so `Azure/static-web-apps-deploy@v1` compiles the bundle with the new `VITE_*` values:

- Go to **GitHub → Actions → Frontend Deploy (Azure Static Web Apps) → Run workflow** (`workflow_dispatch`), **or**
- Push a commit to your deployment branch.

> [!IMPORTANT]
> Check lines 4–8 of [`.github/workflows/deploy-desk-ui.yml`](../.github/workflows/deploy-desk-ui.yml) before enabling production deployments: `branches: ["main"]` and `paths` filters are currently commented out on `push`, meaning pushes to any branch will trigger a deploy once `AZURE_STATIC_WEB_APPS_API_TOKEN` is set.

---

## 5. Building & Deploying Manually (Local or Custom Host)

If you are building locally or deploying to another static host (Firebase Hosting, Netlify, Vercel, Nginx, etc.):

### Step 1: Configure Build-Time Environment Variables

Create `src/clients/desk-ui/.env.production.local` (this file is gitignored and automatically loaded by `vite build`):

```dotenv
VITE_API_BASE_URL=https://<your-booking-api>.azurewebsites.net
VITE_FIREBASE_API_KEY=AIzaSy...
VITE_FIREBASE_AUTH_DOMAIN=officewho-53cec.firebaseapp.com
VITE_FIREBASE_PROJECT_ID=officewho-53cec
VITE_FIREBASE_STORAGE_BUCKET=officewho-53cec.firebasestorage.app
VITE_FIREBASE_MESSAGING_SENDER_ID=1234567890
VITE_FIREBASE_APP_ID=1:1234567890:web:abcdef123456
# Optional:
# VITE_FIREBASE_MEASUREMENT_ID=G-XXXXXXXXXX
```

> Do **not** commit `.env.production.local` or `.env` to Git.

### Step 2: Install, Validate, and Build

Requires **Node.js 22+** (CI uses **Node.js 24**):

```bash
cd src/clients/desk-ui

# 1. Install exact dependencies
npm ci

# 2. Type-check and run unit tests
npm run lint
npm test

# 3. Build production bundle into dist/
npm run build
```

### Step 3: Verify Locally Before Publishing

Preview the compiled production bundle locally:

```bash
npm run preview
```

Open the printed local URL, click **Sign In**, and verify the status indicator shows **`Firebase Auth SDK Connected`** (green dot) instead of `Firebase Configuration Required` (amber dot).

### Step 4: Deploy `dist/`

- **Azure Static Web Apps CLI**:
  ```bash
  npx @azure/static-web-apps-cli deploy ./dist \
    --deployment-token "<AZURE_STATIC_WEB_APPS_API_TOKEN>" \
    --env production
  ```
- **Other Static Hosts (Netlify / Vercel / Nginx / Cloudflare Pages)**:
  - Set the same `VITE_*` variables in your hosting provider's **Build Environment Variables** UI.
  - Set **Root / App directory** to `src/clients/desk-ui`.
  - Set **Build command** to `npm run build` and **Output directory** to `dist`.
  - Configure SPA fallback rewrites to `/index.html` (for Azure Static Web Apps this is handled automatically by [`public/staticwebapp.config.json`](../src/clients/desk-ui/public/staticwebapp.config.json)).

---

## 6. Post-Deployment Verification & Troubleshooting

| Symptom | Likely Cause | Fix |
| :--- | :--- | :--- |
| Still shows **`Firebase Configuration Required`** after deployment | One or more of the 4 required `VITE_FIREBASE_*` vars (`API_KEY`, `AUTH_DOMAIN`, `PROJECT_ID`, `APP_ID`) was missing/empty during `vite build`, or they were added only to Azure Portal Application Settings. | Verify all 4 secrets exist in GitHub Actions Secrets with exact spelling, then **re-run the workflow** to rebuild `dist/`. |
| Sign-in fails with `auth/unauthorized-domain` | The deployed hostname is not allow-listed in Firebase Auth. | Add `<your-app>.azurestaticapps.net` (and any custom domain) under **Firebase Console → Authentication → Settings → Authorized domains**. |
| Sign-in succeeds, then browser requests fail trying to reach `http://localhost:8080` | `VITE_API_BASE_URL` was unset when `vite build` ran. | Set `VITE_API_BASE_URL` to your HTTPS `booking-api` URL (no trailing slash) in GitHub Variables/Secrets and redeploy. |
| Browser reports CORS errors when loading locations/desks/bookings | `booking-api`'s `Cors__AllowedOrigins` does not include the deployed UI origin (or includes a trailing `/`). | Update `Cors__AllowedOrigins` on `booking-api` to match the exact UI origin (`https://...`), and leave the Azure App Service Portal CORS blade empty. |
| API calls return `401 Unauthorized` after signing in | Mismatch between `VITE_FIREBASE_PROJECT_ID` in `desk-ui` and `Firebase__ProjectId` in `booking-api`. | Confirm both are set to `officewho-53cec`. |
