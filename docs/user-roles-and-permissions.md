# Deskination User Roles & Permissions Explainer

This document explains how user roles, authentication, authorization policies, and access controls work on **Deskination**, including the **Manager** role and **My Team** screen implemented for #76 and #77.

---

## 1. Current Role Model (Staff, Manager, Admin, Owner)

Deskination uses a four-tier linear role hierarchy where each higher tier inherits all capabilities of the tiers below it:

```text
Staff (rank 0)  <  Manager (rank 1)  <  Admin (rank 2)  <  Owner (rank 3)
```

> **Terminology Decision (`staff` vs `employee`)**
> Product/documentation and UI display labels use **Staff**, **Manager**, **Admin**, and **Owner**.
> The wire contract and database enum retain **`"employee"`** (C# `Role.Employee`, TypeScript `'employee'`, policy `AuthPolicies.EmployeeOrAdmin`) for backwards compatibility.

### Role Definitions

| Role (Product) | Wire Value | Rank | UI Badge / Label | Purpose |
| :--- | :--- | :---: | :--- | :--- |
| **Staff** | `employee` | `0` | `Workspace Staff` (`UserProfileView`) / department (`Header`) | Standard team members booking desks, checking in, viewing office availability, and seeing colleague presence. |
| **Manager** | `manager` | `1` | `Team Manager` (`Header`, `UserProfileView`) | People managers with read-only visibility into direct reports (`User.ManagerId`): attendance roster, direct-report emails, 7-day schedule grid, and individual stats. |
| **Admin** | `admin` | `2` | `Office Admin` (`Header`) / `Office Operations Admin` (`UserProfileView`) | Workplace operations staff who manage hubs, floorplans, desk allocation rules, approval queues, user roles/reporting lines, and reports. |
| **Owner** | `owner` | `3` | `Platform Owner` (`Header`, `UserProfileView`) | Highest-privilege overall administrator. Inherits all Admin, Manager, and Staff privileges, plus exclusive control over Owner-level accounts and `OwnerOnly` routes. |

---

## 2. How Roles Are Resolved & Enforced

Authentication uses **Firebase Authentication** (`officewho-53cec`) issuing JWT ID tokens verified by `booking-api`. Roles are resolved server-side (the client never trusts `localStorage` for privilege elevation) using the **highest-ranking** source (`RoleExtensions.MaxRole` / `maxWorkspaceRole`):

1. **Firebase JWT custom claims**
   - `role=owner` or `owner=true` → `Owner`
   - `role=admin` or `admin=true` → `Admin`
   - `role=manager` or `manager=true` → `Manager`
   - Otherwise → `Employee` (Staff)
2. **Bootstrap / configured privileged accounts**
   - `BootstrapOwner:Email` (defaults to `seanrafferty89@gmail.com`) and `BootstrapOwner:Id` (`usr-owner-sean`) → always enforced as `Owner`.
   - Seeded fallback admin email `elena.rostova@acme-corp.internal` → recognized as `Admin` in `FirebaseAuthExtensions`.
3. **Database `Users` table record**
   - Matched by normalized email (preferred) or candidate Firebase UID (`usr-{uid}` / `{uid}`).
   - Combined with token/bootstrap role using `MaxRole(serverRole, existingRole)`.

### Key Security & Privacy Invariants

- **Idempotent Bootstrap Owner Seeding:** `DeskinationSeeder.EnsureSeededAsync` and `ResetToDefaultsAsync` always ensure `BootstrapOwner` exists with `Role.Owner`.
- **Anti-Demotion & Self-Elevation Protection:** `PUT /api/users/me` applies `MaxRole` and preserves `ManagerId`—users cannot self-elevate to `manager`/`admin`/`owner` or modify reporting lines.
- **Owner-Only Account Protection:** Only an existing **Owner** can assign `owner` or modify an existing `owner` / bootstrap owner account (`403 Forbidden` otherwise).
- **Email Visibility Rules:**
  - `GET /api/users` and `GET /api/users/{id}` return email addresses to:
    - **Admin / Owner** (all users)
    - **Self** (`GET /api/users/{id}` for own profile)
    - **Manager** (their own direct reports only, `u.ManagerId == caller.Id`)
  - All other lookups omit `email` (`null`, omitted on wire).
- **Strict Manager Scoping:** `GET /api/manager/team` and `GET /api/manager/team/bookings` strictly filter to `u.ManagerId == caller.Id` for `Manager` callers and return `403 Forbidden` if a manager attempts to query another manager's ID or a non-report user.

---

## 3. Authorization Policies & Permissions Matrix

### ASP.NET Core Authorization Policies ([FirebaseAuthExtensions.cs](../src/services/booking-api/Auth/FirebaseAuthExtensions.cs))

| Policy | Satisfied By | Typical Use |
| :--- | :--- | :--- |
| `EmployeeOrAdmin` | Any authenticated user (`Staff`, `Manager`, `Admin`, `Owner`) | Self-service bookings, reading offices/desks/availability, directory, analytics |
| `ManagerOrAdmin` | `Manager`, `Admin`, `Owner` | Read-only team roster (`/api/manager/team`), 7-day team bookings (`/api/manager/team/bookings`), manager checks |
| `AdminOnly` | `Admin`, `Owner` | Locations/floors/desks CRUD, approvals/rejections, creating users, assigning `ManagerId`, diagnostics, workspace reset |
| `OwnerOnly` | `Owner` | Owner-restricted verification and future owner-only platform governance |

### Feature & API Permissions Matrix

| Capability / Endpoint | Staff (`employee`) | Manager (`manager`) | Admin (`admin`) | Owner (`owner`) |
| :--- | :---: | :---: | :---: | :---: |
| Check auth status (`GET /api/auth/status`, `GET /api/health`) | ✅ (public) | ✅ (public) | ✅ (public) | ✅ (public) |
| View own auth profile & user record (`GET /api/auth/me`, `GET /api/users/me`) | ✅ | ✅ | ✅ | ✅ |
| Sync/update own profile (`PUT /api/users/me` — cannot elevate role or change `managerId`) | ✅ | ✅ | ✅ | ✅ |
| Browse locations, floors, desks, availability (`GET /api/locations*`, `GET /api/desks*`) | ✅ | ✅ | ✅ | ✅ |
| View directory (`GET /api/users`) & user (`GET /api/users/{id}`) without email | ✅ | ✅ | ✅ | ✅ |
| View email addresses for **direct reports** (`GET /api/users`, `GET /api/users/{id}`) | ❌ | ✅ (direct reports only) | ✅ (all) | ✅ (all) |
| View team roster & 7-day schedule (`GET /api/manager/team*`, `GET /api/auth/manager-check`) | ❌ (`403`) | ✅ (read-only, own reports) | ✅ (all teams) | ✅ (all teams) |
| Book unreserved desk (`POST /api/bookings`) | ✅ | ✅ | ✅ | ✅ |
| Request approval-required desk (`POST /api/bookings` → `pending_approval`) | ✅ (needs review) | ✅ (needs review) | ✅ (auto-confirmed) | ✅ (auto-confirmed) |
| Approve or reject pending desk requests (`POST /api/bookings/{id}/approve|reject`) | ❌ | ❌ (`403`, read-only) | ✅ | ✅ |
| Manage locations, floorplans & desks (`POST/PUT/PATCH/DELETE /api/locations*`, `/api/desks*`) | ❌ | ❌ | ✅ | ✅ |
| Create/update users & assign `ManagerId` (`POST /api/users`, `PATCH /api/users/{id}/manager`) | ❌ | ❌ | ✅ (non-Owner) | ✅ |
| Pass `AdminOnly` checks & diagnostics (`GET /api/auth/admin-check`, `GET /api/diagnostics`) | ❌ | ❌ | ✅ | ✅ |
| Reset workspace to canonical seed data (`POST /api/workspace/reset`) | ❌ | ❌ | ✅ | ✅ |
| Assign or modify `Owner` / bootstrap owner accounts | ❌ | ❌ | ❌ (`403`) | ✅ |
| Pass `OwnerOnly` checks (`GET /api/auth/owner-check`) | ❌ | ❌ | ❌ | ✅ |

### Navigation Visibility ([Header.tsx](../src/clients/desk-ui/src/components/Header.tsx))
- **Book a Desk**, **My Dashboard**, **Office Directory**, **My Profile**: All authenticated users.
- **My Team**: Visible to **Manager**, **Admin**, and **Owner** only.
- **Office Management**: Visible to **Admin** and **Owner** only.

---

## 4. Locked Decisions (#76 & #77)

- **Terminology:** Display-only rename (`employee` retained on wire/DB, displayed as **Staff** in UI/docs).
- **Manager Access Model:** 4th `manager` role (`employee < manager < admin < owner`) paired with nullable `User.ManagerId` (indexed, FK with `ON DELETE SET NULL` on PostgreSQL) for direct reports.
- **Manager Scope:** Read-only visibility into direct reports (no manager approve/reject mutation rights).
- **Privacy:** Direct-report email addresses visible to their manager (and all emails visible to Admin/Owner); `GET /api/users/{id}` aligned with `GET /api/users` privacy rules.
- **Navigation Gating:** **My Team** gated to `ManagerOrAdmin`; **Office Management** gated to `AdminOnly`.

---

## 5. Relevant Codebase References

- Backend role enum, DTOs & extensions: [DeskBookingModels.cs](../src/services/booking-api/Models/DeskBookingModels.cs)
- Auth policies, claims resolution & `BootstrapOwner`: [FirebaseAuthExtensions.cs](../src/services/booking-api/Auth/FirebaseAuthExtensions.cs)
- Auth verification endpoints: [AuthEndpoints.cs](../src/services/booking-api/Endpoints/AuthEndpoints.cs)
- User directory, privacy guards & `ManagerId` assignment: [UsersEndpoints.cs](../src/services/booking-api/Endpoints/UsersEndpoints.cs)
- Scoped Manager endpoints: [ManagerEndpoints.cs](../src/services/booking-api/Endpoints/ManagerEndpoints.cs)
- EF Core migration (`AddManagerRoleAndUserManagerId`): [Data/Migrations/](../src/services/booking-api/Data/Migrations/)
- Frontend role types & helpers: [deskBooking.ts](../src/clients/desk-ui/src/types/deskBooking.ts), [roleUtils.ts](../src/clients/desk-ui/src/utils/roleUtils.ts)
- Frontend Manager screen & Admin assignment UI: [TeamManagerView.tsx](../src/clients/desk-ui/src/components/TeamManagerView.tsx), [AdminUsersTeamTab.tsx](../src/clients/desk-ui/src/components/AdminUsersTeamTab.tsx)
- Frontend navigation & role profile UI: [Header.tsx](../src/clients/desk-ui/src/components/Header.tsx), [UserProfileView.tsx](../src/clients/desk-ui/src/components/UserProfileView.tsx), [OfficeDirectory.tsx](../src/clients/desk-ui/src/components/OfficeDirectory.tsx)
