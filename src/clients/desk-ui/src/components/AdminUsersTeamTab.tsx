import React, { useMemo, useState } from 'react';
import { createUserApi, updateUserManagerApi } from '../services/apiClient';
import { getRoleDisplayLabel, hasManagerAccess, isOwnerRole } from '../utils/roleUtils';
import type { Role, UserDirectoryItem } from '../types/deskBooking';
import { Users, Search, ShieldCheck, CheckCircle2, AlertCircle } from 'lucide-react';

interface AdminUsersTeamTabProps {
  currentUser: UserDirectoryItem;
  users: UserDirectoryItem[];
  onRefreshWorkspace: () => Promise<void>;
  onToast: (type: 'success' | 'error', message: string) => void;
}

export const AdminUsersTeamTab: React.FC<AdminUsersTeamTabProps> = ({
  currentUser,
  users,
  onRefreshWorkspace,
  onToast,
}) => {
  const [search, setSearch] = useState('');
  const [roleFilter, setRoleFilter] = useState<'all' | Role>('all');
  const [savingUserId, setSavingUserId] = useState<string | null>(null);

  const callerIsOwner = isOwnerRole(currentUser.role);

  const eligibleManagers = useMemo(
    () => users.filter(u => hasManagerAccess(u.role)),
    [users]
  );

  const filteredUsers = useMemo(() => {
    const q = search.trim().toLowerCase();
    return users.filter(u => {
      if (roleFilter !== 'all' && u.role !== roleFilter) return false;
      if (!q) return true;
      return (
        u.name.toLowerCase().includes(q) ||
        (u.email?.toLowerCase().includes(q) ?? false) ||
        u.department.toLowerCase().includes(q) ||
        u.jobTitle.toLowerCase().includes(q)
      );
    });
  }, [users, search, roleFilter]);

  const handleManagerChange = async (user: UserDirectoryItem, newManagerId: string) => {
    const normalized = newManagerId || null;
    setSavingUserId(user.id);
    try {
      await updateUserManagerApi(user.id, normalized);
      await onRefreshWorkspace();
      onToast(
        'success',
        normalized
          ? `Updated reporting manager for ${user.name}.`
          : `Cleared reporting manager for ${user.name}.`
      );
    } catch (err) {
      onToast(
        'error',
        err instanceof Error ? err.message : 'Failed to update reporting manager.'
      );
    } finally {
      setSavingUserId(null);
    }
  };

  const handleRoleChange = async (user: UserDirectoryItem, nextRole: Role) => {
    if (!user.email) {
      onToast('error', 'User email is required to update role.');
      return;
    }

    setSavingUserId(user.id);
    try {
      await createUserApi({
        id: user.id,
        name: user.name,
        email: user.email,
        role: nextRole,
        department: user.department,
        jobTitle: user.jobTitle,
        avatarColor: user.avatarColor,
        managerId: user.managerId,
      });
      await onRefreshWorkspace();
      onToast('success', `Updated role for ${user.name} to ${getRoleDisplayLabel(nextRole)}.`);
    } catch (err) {
      onToast('error', err instanceof Error ? err.message : 'Failed to update user role.');
    } finally {
      setSavingUserId(null);
    }
  };

  return (
    <div className="bg-white rounded-xl border border-slate-200 overflow-hidden shadow-xs">
      <div className="p-5 border-b border-slate-200 flex flex-col md:flex-row md:items-center justify-between gap-4">
        <div>
          <h2 className="text-sm font-bold text-slate-900 flex items-center gap-2">
            <Users className="w-4 h-4 text-teal-600" aria-hidden="true" />
            <span>Users, Roles &amp; Reporting Lines</span>
          </h2>
          <p className="text-xs text-slate-500 mt-0.5">
            Promote staff to Manager/Admin (role upgrades follow anti-demotion policy) and assign reporting managers for the My Team screen.
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          <div className="relative min-w-[200px]">
            <Search className="w-3.5 h-3.5 text-slate-400 absolute left-3 top-1/2 -translate-y-1/2" aria-hidden="true" />
            <input
              type="text"
              aria-label="Search workspace users"
              placeholder="Search users..."
              value={search}
              onChange={e => setSearch(e.target.value)}
              className="w-full pl-8 pr-3 py-1.5 text-xs border border-slate-300 rounded-lg"
            />
          </div>
          <select
            aria-label="Filter users by role"
            value={roleFilter}
            onChange={e => setRoleFilter(e.target.value as 'all' | Role)}
            className="px-2.5 py-1.5 text-xs border border-slate-300 rounded-lg bg-white"
          >
            <option value="all">All Roles</option>
            <option value="employee">Staff</option>
            <option value="manager">Manager</option>
            <option value="admin">Admin</option>
            <option value="owner">Owner</option>
          </select>
        </div>
      </div>

      <div className="overflow-x-auto">
        <table className="w-full text-left border-collapse min-w-[760px]">
          <thead>
            <tr className="bg-slate-50 border-b border-slate-200 text-[11px] font-semibold text-slate-600">
              <th className="py-3 px-4">User</th>
              <th className="py-3 px-4">Department &amp; Title</th>
              <th className="py-3 px-4">Role</th>
              <th className="py-3 px-4">Reports To (Manager)</th>
              <th className="py-3 px-4 text-right">Status</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100 text-xs">
            {filteredUsers.map(user => {
              const targetIsOwner = isOwnerRole(user.role);
              const lockedForCaller = targetIsOwner && !callerIsOwner;
              const isSaving = savingUserId === user.id;

              return (
                <tr key={user.id} className="hover:bg-slate-50/50">
                  <td className="py-3 px-4">
                    <div className="flex items-center gap-2.5">
                      <div
                        className={`w-8 h-8 rounded-full ${user.avatarColor || 'bg-slate-700'} text-white flex items-center justify-center text-[11px] font-bold shrink-0`}
                        aria-hidden="true"
                      >
                        {(user.name || 'U')
                          .split(' ')
                          .slice(0, 2)
                          .map(n => n[0])
                          .join('')}
                      </div>
                      <div className="min-w-0">
                        <div className="font-semibold text-slate-900 truncate">{user.name}</div>
                        <div className="text-[11px] text-slate-500 truncate">
                          {user.email || '—'}
                        </div>
                      </div>
                    </div>
                  </td>
                  <td className="py-3 px-4">
                    <div className="text-slate-800">{user.department}</div>
                    <div className="text-[11px] text-slate-500">{user.jobTitle}</div>
                  </td>
                  <td className="py-3 px-4">
                    <select
                      aria-label={`Role for ${user.name}`}
                      disabled={lockedForCaller || isSaving || user.role === 'owner'}
                      value={user.role}
                      onChange={e => void handleRoleChange(user, e.target.value as Role)}
                      className="px-2.5 py-1.5 text-xs border border-slate-300 rounded-md bg-white disabled:bg-slate-100 disabled:text-slate-500"
                    >
                      <option value="employee" disabled={user.role !== 'employee'}>
                        Staff
                      </option>
                      <option value="manager" disabled={user.role === 'admin' || user.role === 'owner'}>
                        Manager
                      </option>
                      <option value="admin" disabled={user.role === 'owner'}>
                        Admin
                      </option>
                      {user.role === 'owner' && <option value="owner">Owner</option>}
                    </select>
                  </td>
                  <td className="py-3 px-4">
                    <select
                      aria-label={`Manager for ${user.name}`}
                      disabled={lockedForCaller || isSaving}
                      value={user.managerId || ''}
                      onChange={e => void handleManagerChange(user, e.target.value)}
                      className="px-2.5 py-1.5 text-xs border border-slate-300 rounded-md bg-white disabled:bg-slate-100 disabled:text-slate-500 max-w-[220px]"
                    >
                      <option value="">No Manager</option>
                      {eligibleManagers
                        .filter(m => m.id !== user.id)
                        .map(m => (
                          <option key={m.id} value={m.id}>
                            {m.name} ({getRoleDisplayLabel(m.role)})
                          </option>
                        ))}
                    </select>
                  </td>
                  <td className="py-3 px-4 text-right">
                    {isSaving ? (
                      <span className="text-[11px] text-indigo-600 font-medium">Saving...</span>
                    ) : lockedForCaller ? (
                      <span className="inline-flex items-center gap-1 text-[11px] text-amber-800 bg-amber-50 border border-amber-200 px-2 py-0.5 rounded-full">
                        <ShieldCheck className="w-3 h-3" aria-hidden="true" />
                        Owner-only
                      </span>
                    ) : (
                      <span className="inline-flex items-center gap-1 text-[11px] text-emerald-700">
                        <CheckCircle2 className="w-3.5 h-3.5" aria-hidden="true" />
                        Synced
                      </span>
                    )}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>

      {filteredUsers.length === 0 && (
        <div className="p-8 text-center text-xs text-slate-500 flex items-center justify-center gap-2">
          <AlertCircle className="w-4 h-4 text-slate-400" aria-hidden="true" />
          <span>No matching users found.</span>
        </div>
      )}
    </div>
  );
};
