import type { Role } from '../types/deskBooking';

const ROLE_RANK: Record<Role, number> = {
  employee: 0,
  manager: 1,
  admin: 2,
  owner: 3,
};

export function hasManagerAccess(role?: Role | null): boolean {
  return role === 'manager' || role === 'admin' || role === 'owner';
}

export function hasAdminAccess(role?: Role | null): boolean {
  return role === 'admin' || role === 'owner';
}

export function isOwnerRole(role?: Role | null): boolean {
  return role === 'owner';
}

export function getRoleDisplayLabel(role?: Role | null): string {
  switch (role) {
    case 'owner':
      return 'Owner';
    case 'admin':
      return 'Admin';
    case 'manager':
      return 'Manager';
    default:
      return 'Staff';
  }
}

export function getRoleBadgeLabel(role?: Role | null): string {
  switch (role) {
    case 'owner':
      return 'Platform Owner';
    case 'admin':
      return 'Office Operations Admin';
    case 'manager':
      return 'Team Manager';
    default:
      return 'Workspace Staff';
  }
}

export function maxWorkspaceRole(first?: Role | null, second?: Role | null): Role {
  const r1: Role = first ?? 'employee';
  const r2: Role = second ?? 'employee';
  return ROLE_RANK[r1] >= ROLE_RANK[r2] ? r1 : r2;
}
