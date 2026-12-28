# Deskination User Roles & Permissions Explainer

This document explains how user roles, authentication, authorization policies, and access controls work on **Deskination**, and outlines the planned evolution toward a **Manager screen** for team-level visibility.

---

## 1. Current Role Model (Staff, Admin, Owner)

Deskination currently uses a three-tier linear role hierarchy where each higher tier inherits all capabilities of the tiers below it:

```text
Staff (rank 0)  <  Admin (rank 1)  <  Owner (rank 2)
```

> **Terminology Note (`staff` vs `employee`)**
> Product/documentation terminology uses **Staff**, **Admin**, and **Owner**.
> In the current wire contract and codebase, the lowest tier is still named **`employee`** (C# `Role.Employee` serialized as `"employee"` in [DeskBookingModels.cs](../src/services/booking-api/Models/DeskBookingModels.cs), TypeScript `'employee'` in [deskBooking.ts](../src/clients/desk-ui/src/types/deskBooking.ts), and policy name `AuthPolicies.EmployeeOrAdmin`).
> Before introducing any new role tier, decide whether to:
> - **Option A (Display-only rename):** Keep `"employee"` on the wire/DB for backwards compatibility and standardize UI labels/docs on **Staff**.
> - **Option B (Breaking contract rename):** Migrate the enum value from `"employee"` → `"staff"` across EF Core data, `booking-api`, `desk-ui`, Firebase custom claims, and tests.

### Role Definitions

| Role (Product) | Current Wire Value | Rank | UI Badge / Label | Purpose |
| :--- | :--- | :---: | :--- | :--- |
| **Staff** | `employee` | `0` | `Workspace Employee` (`UserProfileView`) / department (`Header`) | Standard team members booking desks, checking in, viewing office availability, and seeing where colleagues are sitting. |
| **Admin** | `admin` | `1` | `Office Admin` (`Header`) / `Office Operations Admin` (`UserProfileView`) | Workplace operations staff who manage office hubs, floorplans, desk allocation rules, approval queues, user creation, and reports. |
| **Owner** | `owner` | `2` | `Platform Owner` (`Header`, `UserProfileView`) | Highest-privilege overall administrator. Inherits all Admin and Staff privileges, plus exclusive control over Owner-level accounts and `OwnerOnly` routes. |

---

## 2. How Roles Are Resolved & Enforced

Authentication uses **Firebase Authentication** (`officewho-53cec`) issuing JWT ID tokens verified by `booking-api`. Roles are resolved server-side (the client never trusts `localStorage` for privilege elevation) using the **highest-ranking** source (`RoleExtensions.MaxRole` / `maxWorkspaceRole`):

1. **Firebase JWT custom claims**
   - `role=owner` or `owner=true` → `Owner`
   - `role=admin` or `admin=true` → `Admin`
   - Otherwise → `Employee` (Staff)
2. **Bootstrap / configured privileged accounts**
   - `BootstrapOwner:Email` (defaults to `seanrafferty89@gmail.com`) and `BootstrapOwner:Id` (`usr-owner-sean`) → always enforced as `Owner`.
   - Seeded fallback admin email `elena.rostova@acme-corp.internal` → recognized as `Admin` in `FirebaseAuthExtensions`.
3. **Database `Users` table record**
   - Matched by normalized email (preferred) or candidate Firebase UID (`usr-{uid}` / `{uid}`).
   - Combined with token/bootstrap role using `MaxRole(serverRole, existingRole)`.

### Key Security & Lockout Invariants

- **Idempotent Bootstrap Owner Seeding:** `DeskinationSeeder.EnsureSeededAsync` and `ResetToDefaultsAsync` (`POST /api/workspace/reset`) always ensure the configured `BootstrapOwner` exists with `Role.Owner`—even on already-populated databases.
- **Anti-Demotion Protection:** Neither `PUT /api/users/me` nor `POST /api/users` will downgrade an existing role (`MaxRole` is applied) or downgrade the bootstrap owner account.
- **Owner-Only Account Protection:** Only an existing **Owner** can assign `owner` or modify an existing `owner` / bootstrap owner account via `POST /api/users` (other callers receive `403 Forbidden`).
- **Email Visibility Control:** `GET /api/users` strips `email` (`null`) from `UserDirectoryItemDto` for non-Admin/non-Owner callers. Only Admins and Owners receive directory emails.

---

## 3. Authorization Policies & Permissions Matrix

### ASP.NET Core Authorization Policies ([FirebaseAuthExtensions.cs](../src/services/booking-api/Auth/FirebaseAuthExtensions.cs))

| Policy | Satisfied By | Typical Use |
| :--- | :--- | :--- |
| `EmployeeOrAdmin` | Any authenticated user (`Staff`, `Admin`, `Owner`) | Self-service bookings, reading offices/desks/availability, viewing directory and analytics |
| `AdminOnly` | `Admin`, `Owner` | Managing locations/floors/desks, approving/rejecting requests, creating users, diagnostics, workspace reset |
| `OwnerOnly` | `Owner` | Owner-restricted verification and future owner-only platform governance |

### Feature & API Permissions Matrix

| Capability / Endpoint | Staff (`employee`) | Admin (`admin`) | Owner (`owner`) |
| :--- | :---: | :---: | :---: |
| Check auth status (`GET /api/auth/status`, `GET /api/health`) | ✅ (public) | ✅ (public) | ✅ (public) |
| View own auth profile & user record (`GET /api/auth/me`, `GET /api/users/me`) | ✅ | ✅ | ✅ |
| Sync/update own profile (`PUT /api/users/me` — cannot elevate role) | ✅ | ✅ | ✅ |
| Browse locations, floors, desks, availability (`GET /api/locations*`, `GET /api/desks*`) | ✅ | ✅ | ✅ |
| View directory (`GET /api/users`) without email | ✅ | ✅ | ✅ |
| View directory (`GET /api/users`) with email addresses | ❌ | ✅ | ✅ |
| View colleague presence & occupancy analytics (`GET /api/locations/{id}/colleagues`, `GET /api/workspace/analytics`) | ✅ | ✅ | ✅ |
| View booking stats (`GET /api/users/{id}/stats`) | ✅ | ✅ | ✅ |
| Book unreserved desk (`POST /api/bookings`) | ✅ | ✅ | ✅ |
| Request approval-required desk (`POST /api/bookings` → `pending_approval`) | ✅ (needs review) | ✅ (auto-confirmed) | ✅ (auto-confirmed) |
| Book desk designated to another user/department | ❌ (`403` unless approval request) | ✅ (override) | ✅ (override) |
| Modify / cancel / check-in own bookings (`PUT/DELETE /api/bookings/{id}`, `cancel`, `check-in`) | ✅ (own only) | ✅ (any) | ✅ (any) |
| Approve or reject pending desk requests (`POST /api/bookings/{id}/approve|reject`) | ❌ | ✅ | ✅ |
| Create/update/delete locations & floorplan elements (`POST/PUT/DELETE /api/locations*`, `PUT .../elements`) | ❌ | ✅ | ✅ |
| Create/update/delete desks & allocation/positions (`POST/PUT/PATCH/DELETE /api/desks*`) | ❌ | ✅ | ✅ |
| Create/update workspace users (`POST /api/users`, non-Owner) | ❌ | ✅ | ✅ |
| Pass `AdminOnly` checks & view diagnostics (`GET /api/auth/admin-check`, `GET /api/diagnostics`) | ❌ | ✅ | ✅ |
| Reset workspace to canonical seed data (`POST /api/workspace/reset`) | ❌ | ✅ | ✅ |
| Assign or modify `Owner` / bootstrap owner accounts (`POST /api/users`) | ❌ | ❌ (`403`) | ✅ |
| Pass `OwnerOnly` checks (`GET /api/auth/owner-check`) | ❌ | ❌ | ✅ |

> **Current UI Note**
> In [Header.tsx](../src/clients/desk-ui/src/components/Header.tsx), the **Office Management** nav item is currently visible to all signed-in users; actual mutation endpoints are strictly enforced by `AdminOnly` / `OwnerOnly` on `booking-api`. Consider aligning nav visibility and route guards once role-based views (including the Manager screen) are added.

---

## 4. Planned Addition: Manager Screen & Team Visibility

Right now, the platform only models `Department` as a free-text string on `User`—there is **no** reporting line (`managerId`), **no** explicit team entity, and **no** dedicated Manager view for seeing individual team members' office attendance and bookings.

### Why We Need It
- **Team leads / managers** often need to see who from their team is booked in (and where/when) without needing full **Admin** access to edit floorplans, manage desks, or reset the workspace.
- Currently, **Staff** can view the company-wide **Office Directory**, while **Admin/Owner** have the full **Office Management** console. A **Manager screen** bridges that gap.

### Two Design Options to Decide

| Option | How It Works | Pros | Cons |
| :--- | :--- | :--- | :--- |
| **1. Add a `manager` Role** (`staff < manager < admin < owner`) | Extend `Role` enum, add `ManagerOrAdmin` auth policy, and gate the Manager screen + team endpoints behind it. | Clean, explicit RBAC tier; easy to reason about in policies and UI badges. | Users who manage a team are a distinct role tier even if their only extra need is seeing direct reports. |
| **2. Keep 3 Roles + Team/Manager Assignment** | Keep `staff`, `admin`, `owner` and add `managerId` (or a `Teams` table with `leadUserId`). Any user with direct reports (or designated team lead) gets access to the Manager screen. | Matches real org structures (even an Admin or Staff tech lead can manage a team); avoids role proliferation. | Slightly more nuanced authorization logic (policy checks team relationship rather than a single role rank). |

### Proposed Manager Screen Capabilities (Scope)
- **Team Roster & Today's Status:** List individual users on the manager's team with current-day status (`In Office — Desk / Slot`, `Pending Approval`, `Remote / No Booking`).
- **Upcoming Schedule Grid:** Day/week view showing which days each individual team member plans to be in which office/floor/desk.
- **Individual Attendance & Booking Stats:** Reuse `GET /api/users/{id}/stats` (e.g., days in office this month, preferred slot, most common desk, upcoming/cancelled counts) scoped to team members.
- **Optional Future Scope (Confirm):**
  - Ability for managers to **approve/reject** desk requests for their own team members (today this is `AdminOnly`).
  - Exportable **team attendance summary** (CSV) for the manager's team only.
  - Ability for **Admin/Owner** to assign a user's `managerId` / team in the Admin Console.

### Suggested Data & API Additions (When Scheduled)
- **Data Model:** Add nullable `ManagerId` on `User` (and/or a dedicated `Teams` table if users can belong to multiple teams). Consider keeping `Department` for hub/zone filtering and using `ManagerId` for reporting hierarchy.
- **API Endpoints (Scoped & Paginated):**
  - `GET /api/manager/team` (or `GET /api/users?managerId=me`) — returns team members with optional email/stats scoping.
  - `GET /api/manager/team/bookings?from=YYYY-MM-DD&to=YYYY-MM-DD` — bounded bookings for the caller's direct reports only.
- **Privacy & Security Check:**
  - Confirm whether **Managers** should see email addresses and cancelled bookings for their direct reports only (and never for users outside their team).
  - Ensure `PUT /api/users/me` cannot let a user self-assign themselves as someone else's manager or elevate into `manager`.
  - Keep `GET /api/users/{id}` aligned with directory privacy rules (non-admins shouldn't bypass email stripping via ID lookup).

---

## 5. Open Decisions Before Implementation

1. **Terminology / Wire Rename:** Keep `"employee"` on the wire and label it **Staff** in the UI/docs, or migrate `"employee"` → `"staff"` everywhere?
2. **Manager Access Model:** Introduce a 4th `manager` role (`staff < manager < admin < owner`), or keep the 3 roles and derive Manager screen access from `managerId` / team leadership?
3. **Team Definition:** Define "team" by direct reports (`User.ManagerId`), by `Department`, or by an explicit `Teams` entity?
4. **Manager Approval Rights:** Should managers be read-only (visibility into team attendance/bookings), or should they also approve `pending_approval` desk requests for their team?
5. **Email & Stats Privacy:** Should managers see email addresses and cancellation rates for their team members only?
6. **Navigation Visibility:** Should the **Office Management** tab in `Header.tsx` be hidden for non-Admin/non-Owner users, and should **My Team / Manager View** appear only for eligible managers (plus Admin/Owner)?

---

## 6. Relevant Codebase References

- Backend role enum & extensions: [DeskBookingModels.cs](../src/services/booking-api/Models/DeskBookingModels.cs)
- Auth policies, claims resolution & `BootstrapOwner`: [FirebaseAuthExtensions.cs](../src/services/booking-api/Auth/FirebaseAuthExtensions.cs)
- Auth verification endpoints: [AuthEndpoints.cs](../src/services/booking-api/Endpoints/AuthEndpoints.cs)
- User directory, profile sync & creation guards: [UsersEndpoints.cs](../src/services/booking-api/Endpoints/UsersEndpoints.cs)
- Seeding & bootstrap owner enforcement: [DeskinationSeeder.cs](../src/services/booking-api/Data/DeskinationSeeder.cs)
- Frontend role types & helpers: [deskBooking.ts](../src/clients/desk-ui/src/types/deskBooking.ts), [roleUtils.ts](../src/clients/desk-ui/src/utils/roleUtils.ts)
- Frontend auth & role UI: [authService.ts](../src/clients/desk-ui/src/services/authService.ts), [Header.tsx](../src/clients/desk-ui/src/components/Header.tsx), [UserProfileView.tsx](../src/clients/desk-ui/src/components/UserProfileView.tsx), [OfficeDirectory.tsx](../src/clients/desk-ui/src/components/OfficeDirectory.tsx)
