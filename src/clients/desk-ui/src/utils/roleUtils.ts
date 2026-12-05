import type { Role } from '../types/deskBooking';

const ROLE_RANK: Record<Role, number> = {
  employee: 0,
  admin: 1,
  owner: 2,
};

export function hasAdminAccess(role?: Role | null): boolean {
  return role === 'admin' || role === 'owner';
}

export function isOwnerRole(role?: Role | null): boolean {
  return role === 'owner';
}

export function maxWorkspaceRole(first?: Role | null, second?: Role | null): Role {
  const r1: Role = first ?? 'employee';
  const r2: Role = second ?? 'employee';
  return ROLE_RANK[r1] >= ROLE_RANK[r2] ? r1 : r2;
}
