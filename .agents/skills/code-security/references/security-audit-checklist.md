# Deskination Security Audit Checklist

## 1. Severity Classification

| Severity | Criteria in Deskination |
| :--- | :--- |
| **Critical** | Unauthenticated access to protected `/api/*` data, arbitrary `Role.Admin` privilege escalation, or committed production secrets/private keys. |
| **High** | Cross-user booking tampering (IDOR on cancel/check-in), bypassed `designated` or `maintenance` desk rules, XSS via user-controlled workspace fields, or silent auth bypass. |
| **Medium** | Missing server-side input/date/limit validation, overly broad CORS origins in non-dev environments, or non-essential cookies/tracking active before consent. |
| **Low** | Verbose error details leaking internal paths/stack traces, missing security headers, or hardening gaps limited to local dev defaults. |

## 2. Backend Security Targets (`src/services/booking-api`)

- **`Auth/FirebaseAuthExtensions.cs`**:
  - Verify `AddJwtBearer` validates `Issuer`, `Audience`, and `Lifetime`.
  - Check `AdminOnly` (`AdminRoleAuthorizationHandler` + `IsAdminUser()`) so verified JWT claims (`role == "admin"`, `admin == "true"`, or bootstrap admin email) and DB-persisted `Role.Admin` stay aligned with `ResolveAuthenticatedUserAsync` / `ResolveWorkspaceUserAsync`.
- **`Endpoints/UsersEndpoints.cs`**:
  - Inspect `PUT /api/users/me`: ensure email/ID matching uses `principal.GetEmail()` and `principal.GetFirebaseUid()` rather than trusting `request.Email` or `request.Id` to look up and inherit an existing `Role.Admin` record.
  - Inspect `POST /api/users`: ensure it enforces `AuthPolicies.AdminOnly` so non-admin callers cannot overwrite existing user profiles or emails (IDOR prevention).

### Route Authorization Matrix (Required Invariant)

| Route Group | Read Routes | Mutation Routes | Notes |
| :--- | :--- | :--- | :--- |
| `/api/health`, `/api/auth/status` | Anonymous | None | No sensitive counts or secrets |
| `/api/auth/*` | `EmployeeOrAdmin` (`/me`), `AdminOnly` (`/admin-check`) | None | Verified via `SecurityAndPerformanceGuardTests` |
| `/api/users/*` | `EmployeeOrAdmin` | `PUT /api/users/me` (`EmployeeOrAdmin`), `POST /api/users` (`AdminOnly`) | `PUT /me` trusts claims only |
| `/api/locations/*` | `EmployeeOrAdmin` | All `POST`/`PUT`/`DELETE` require `AdminOnly` | Cascade deletes desks/bookings |
| `/api/desks/*` | `EmployeeOrAdmin` | All `POST`/`PUT`/`PATCH`/`DELETE` require `AdminOnly` | Validates bounds and allocation |
| `/api/bookings/*` | `EmployeeOrAdmin` | Create/Update/Cancel/CheckIn verify owner or admin; `/approve` & `/reject` require `AdminOnly` | Enforces active slot & policy rules |
| `/api/workspace/*` | None | `POST /api/workspace/reset` (`AdminOnly`) | Resets canonical seed data |

- **`Endpoints/BookingsEndpoints.cs`**:
  - Verify `POST /api/bookings` validates `YYYY-MM-DD` dates, enforces `Location.AdvanceBookingDaysLimit`, checks `DeskStatus.Maintenance`, enforces `designatedUserId`/`designatedDepartment`, and forces `BookingStatus.PendingApproval` on `requires_approval` desks for non-admin callers.
  - Verify `POST /api/bookings/{id}/check-in`, `cancel`, `approve`, and `reject` guard against invalid state transitions and verify caller ownership (or `AdminOnly` for approve/reject and cancelling another user's booking).
- **`Endpoints/DesksEndpoints.cs` & `Endpoints/LocationsEndpoints.cs`**:
  - Confirm all create/update/delete/position/allocation mutations require `AuthPolicies.AdminOnly`.
  - Confirm `DELETE` routes clean up or reject orphaned child records (`Booking` rows referencing deleted desks).
- **`Program.cs`**:
  - Ensure `AddCors` origins come from `IConfiguration` rather than hardcoded values when deploying beyond local `localhost:3000`/`5173`.
  - Ensure `MapOpenApi()` remains scoped to `IsDevelopment()`.

## 3. Frontend Security & Privacy Targets (`src/clients/desk-ui`)

- **`src/config/firebase.ts` & `src/services/authService.ts`**:
  - Runtime Firebase config in `localStorage` (`deskination_firebase_config_v1`) only stores public Firebase web app config, never admin service account keys.
  - `mapFirebaseUserToWorkspaceUser` must NEVER accept or elevate `'admin'` role from `localStorage` (`storedMeta?.role`) or client-side `overrideMeta?.role`.
- **`src/services/apiClient.ts`**:
  - All authenticated requests attach the Firebase ID token via `Authorization: Bearer <token>` and propagate HTTP failures cleanly without exposing token strings in error messages.
- **`src/components/CookieConsentBanner.tsx` & `src/utils/cookieConsent.ts`**:
  - Non-essential categories (`analytics`, `marketing`) default to `false` and remain inactive until explicit consent is saved in `deskination_cookie_consent_v1`.
- **`src/utils/calendarExport.ts`**:
  - Sanitize/escape newlines (`\r`, `\n`) and RFC 5545 control characters (`\`, `;`, `,`) in user-supplied desk/location/user names when generating `.ics` payloads.
