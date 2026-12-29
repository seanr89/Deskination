import React, { useCallback, useEffect, useMemo, useState } from 'react';
import {
  useWorkspaceActions,
  useWorkspaceDataContext,
} from '../context/DeskBookingContext';
import {
  fetchManagerTeamPage,
  fetchManagerTeamBookingsPage,
  fetchUserStats,
  isAbortError,
} from '../services/apiClient';
import { formatIsoDate, getTodayIsoDate } from '../utils/dateUtils';
import { getRoleDisplayLabel, hasAdminAccess, hasManagerAccess } from '../utils/roleUtils';
import { useDebouncedValue } from '../hooks/useDebouncedValue';
import { SEARCH_DEBOUNCE_MS } from '../utils/searchUtils';
import type {
  TeamAttendanceStatus,
  TeamBookingItem,
  TeamMemberSummary,
  UserStats,
} from '../types/deskBooking';
import {
  Users,
  Search,
  MapPin,
  Mail,
  CalendarDays,
  Clock,
  Hourglass,
  Home,
  BarChart3,
  ChevronLeft,
  ChevronRight,
  RefreshCw,
  AlertCircle,
  X,
} from 'lucide-react';

function addDays(isoDate: string, days: number): string {
  const [y, m, d] = isoDate.split('-').map(Number);
  const dt = new Date(Date.UTC(y, (m || 1) - 1, (d || 1) + days));
  return formatIsoDate(dt);
}

function formatShortDay(isoDate: string): { weekday: string; dayLabel: string } {
  const [y, m, d] = isoDate.split('-').map(Number);
  const dt = new Date(Date.UTC(y, (m || 1) - 1, d || 1));
  return {
    weekday: dt.toLocaleDateString('en-US', { weekday: 'short', timeZone: 'UTC' }),
    dayLabel: dt.toLocaleDateString('en-US', { month: 'short', day: 'numeric', timeZone: 'UTC' }),
  };
}

function getInitials(name: string): string {
  return (name || 'U')
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map(p => p[0]?.toUpperCase() ?? '')
    .join('') || 'U';
}

export const TeamManagerView: React.FC = () => {
  const { currentUser, users, locations } = useWorkspaceDataContext();
  const { ensureUsersLoaded } = useWorkspaceActions();

  const isAdmin = hasAdminAccess(currentUser.role);
  const canView = hasManagerAccess(currentUser.role);

  const [tab, setTab] = useState<'roster' | 'schedule'>('roster');
  const [selectedDate, setSelectedDate] = useState<string>(() => getTodayIsoDate());
  const [search, setSearch] = useState('');
  const debouncedSearch = useDebouncedValue(search, SEARCH_DEBOUNCE_MS);
  const [statusFilter, setStatusFilter] = useState<'all' | TeamAttendanceStatus>('all');
  const [locationFilter, setLocationFilter] = useState<string>('all');
  const [managerFilter, setManagerFilter] = useState<string>(isAdmin ? 'all' : 'me');

  const [team, setTeam] = useState<TeamMemberSummary[]>([]);
  const [teamTotal, setTeamTotal] = useState(0);
  const [isLoadingTeam, setIsLoadingTeam] = useState(false);
  const [teamError, setTeamError] = useState<string | null>(null);

  const [scheduleBookings, setScheduleBookings] = useState<TeamBookingItem[]>([]);
  const [isLoadingSchedule, setIsLoadingSchedule] = useState(false);
  const [scheduleError, setScheduleError] = useState<string | null>(null);

  const [statsMember, setStatsMember] = useState<TeamMemberSummary | null>(null);
  const [memberStats, setMemberStats] = useState<UserStats | null>(null);
  const [isLoadingStats, setIsLoadingStats] = useState(false);
  const [statsError, setStatsError] = useState<string | null>(null);

  useEffect(() => {
    if (isAdmin) {
      void ensureUsersLoaded();
    }
  }, [isAdmin, ensureUsersLoaded]);

  const eligibleManagers = useMemo(
    () => users.filter(u => hasManagerAccess(u.role)),
    [users]
  );

  const weekDates = useMemo(
    () => Array.from({ length: 7 }, (_, i) => addDays(selectedDate, i)),
    [selectedDate]
  );

  const loadTeam = useCallback(
    async (signal?: AbortSignal) => {
      if (!canView) return;
      setIsLoadingTeam(true);
      setTeamError(null);
      try {
        const res = await fetchManagerTeamPage(
          {
            date: selectedDate,
            search: debouncedSearch || undefined,
            locationId: locationFilter !== 'all' ? locationFilter : undefined,
            status: statusFilter !== 'all' ? statusFilter : undefined,
            managerId: isAdmin ? managerFilter : undefined,
            limit: 100,
          },
          { signal }
        );
        if (!signal?.aborted) {
          setTeam(res.items);
          setTeamTotal(res.totalCount);
        }
      } catch (err) {
        if (!isAbortError(err) && !signal?.aborted) {
          setTeamError(
            err instanceof Error ? err.message : 'Failed to load team attendance roster.'
          );
        }
      } finally {
        if (!signal?.aborted) {
          setIsLoadingTeam(false);
        }
      }
    },
    [canView, selectedDate, debouncedSearch, locationFilter, statusFilter, isAdmin, managerFilter]
  );

  const loadSchedule = useCallback(
    async (signal?: AbortSignal) => {
      if (!canView) return;
      setIsLoadingSchedule(true);
      setScheduleError(null);
      try {
        const from = weekDates[0];
        const to = weekDates[weekDates.length - 1];
        const res = await fetchManagerTeamBookingsPage(
          {
            from,
            to,
            locationId: locationFilter !== 'all' ? locationFilter : undefined,
            managerId: isAdmin ? managerFilter : undefined,
            limit: 200,
          },
          { signal }
        );
        if (!signal?.aborted) {
          setScheduleBookings(res.items);
        }
      } catch (err) {
        if (!isAbortError(err) && !signal?.aborted) {
          setScheduleError(
            err instanceof Error ? err.message : 'Failed to load upcoming team schedule.'
          );
        }
      } finally {
        if (!signal?.aborted) {
          setIsLoadingSchedule(false);
        }
      }
    },
    [canView, weekDates, locationFilter, isAdmin, managerFilter]
  );

  useEffect(() => {
    const controller = new AbortController();
    void loadTeam(controller.signal);
    return () => controller.abort();
  }, [loadTeam]);

  useEffect(() => {
    if (tab !== 'schedule') return;
    const controller = new AbortController();
    void loadSchedule(controller.signal);
    return () => controller.abort();
  }, [tab, loadSchedule]);

  const handleOpenStats = async (member: TeamMemberSummary) => {
    setStatsMember(member);
    setMemberStats(null);
    setStatsError(null);
    setIsLoadingStats(true);
    try {
      const stats = await fetchUserStats(member.id, {
        referenceDate: selectedDate,
        month: selectedDate.slice(0, 7),
      });
      setMemberStats(stats);
    } catch (err) {
      setStatsError(err instanceof Error ? err.message : 'Unable to load booking statistics.');
    } finally {
      setIsLoadingStats(false);
    }
  };

  const summaryCounts = useMemo(() => {
    let inOffice = 0;
    let pending = 0;
    let remote = 0;
    for (const member of team) {
      if (member.attendanceStatus === 'in_office') inOffice++;
      else if (member.attendanceStatus === 'pending_approval') pending++;
      else remote++;
    }
    return { inOffice, pending, remote };
  }, [team]);

  const bookingsByUserAndDate = useMemo(() => {
    const map = new Map<string, TeamBookingItem[]>();
    for (const b of scheduleBookings) {
      const key = `${b.userId}::${b.date}`;
      const existing = map.get(key);
      if (existing) existing.push(b);
      else map.set(key, [b]);
    }
    return map;
  }, [scheduleBookings]);

  if (!canView) {
    return (
      <div className="bg-white rounded-xl border border-slate-200 p-10 text-center space-y-2">
        <Users className="w-8 h-8 text-slate-400 mx-auto" aria-hidden="true" />
        <h1 className="text-lg font-bold text-slate-900">Manager Access Required</h1>
        <p className="text-xs text-slate-500">
          The My Team view is only available to Managers, Office Admins, and Platform Owners.
        </p>
      </div>
    );
  }

  return (
    <div className="space-y-6">
      {/* Banner */}
      <section className="bg-white rounded-xl border border-slate-200 p-6 shadow-xs flex flex-col lg:flex-row lg:items-center justify-between gap-4">
        <div className="space-y-1">
          <div className="inline-flex items-center gap-1.5 text-xs font-semibold text-teal-700 bg-teal-50 border border-teal-200 px-2.5 py-0.5 rounded-full">
            <Users className="w-3.5 h-3.5" aria-hidden="true" />
            <span>{isAdmin ? 'Admin Team Oversight' : 'Manager View · Read-Only'}</span>
          </div>
          <h1 className="text-xl font-bold tracking-tight text-slate-900">
            My Team &amp; Attendance
          </h1>
          <p className="text-xs text-slate-500">
            Track daily office presence, upcoming desk reservations, and attendance stats for your direct reports.
          </p>
        </div>

        <div className="flex flex-wrap items-center gap-2">
          <div className="flex items-center gap-1 p-1 bg-slate-100 rounded-lg text-xs font-medium">
            <button
              type="button"
              onClick={() => setTab('roster')}
              className={`px-3 py-1.5 rounded-md transition-colors ${
                tab === 'roster'
                  ? 'bg-white text-slate-900 shadow-xs font-semibold'
                  : 'text-slate-600 hover:text-slate-900'
              }`}
            >
              Team Roster ({teamTotal})
            </button>
            <button
              type="button"
              onClick={() => setTab('schedule')}
              className={`px-3 py-1.5 rounded-md transition-colors flex items-center gap-1.5 ${
                tab === 'schedule'
                  ? 'bg-white text-slate-900 shadow-xs font-semibold'
                  : 'text-slate-600 hover:text-slate-900'
              }`}
            >
              <CalendarDays className="w-3.5 h-3.5" aria-hidden="true" />
              7-Day Schedule
            </button>
          </div>
        </div>
      </section>

      {/* Summary KPI Cards */}
      <section aria-label="Team attendance summary" className="grid grid-cols-2 lg:grid-cols-4 gap-4">
        <div className="bg-white rounded-xl border border-slate-200 p-4">
          <div className="flex items-center gap-2 text-xs font-medium text-slate-500">
            <Users className="w-3.5 h-3.5 text-teal-600" aria-hidden="true" />
            <span>Team Members</span>
          </div>
          <div className="mt-1.5 text-2xl font-bold text-slate-900">{teamTotal}</div>
        </div>

        <div className="bg-white rounded-xl border border-slate-200 p-4">
          <div className="flex items-center gap-2 text-xs font-medium text-slate-500">
            <MapPin className="w-3.5 h-3.5 text-emerald-600" aria-hidden="true" />
            <span>In Office</span>
          </div>
          <div className="mt-1.5 text-2xl font-bold text-emerald-700">{summaryCounts.inOffice}</div>
        </div>

        <div className="bg-white rounded-xl border border-slate-200 p-4">
          <div className="flex items-center gap-2 text-xs font-medium text-slate-500">
            <Hourglass className="w-3.5 h-3.5 text-amber-600" aria-hidden="true" />
            <span>Pending Approval</span>
          </div>
          <div className="mt-1.5 text-2xl font-bold text-amber-700">{summaryCounts.pending}</div>
        </div>

        <div className="bg-white rounded-xl border border-slate-200 p-4">
          <div className="flex items-center gap-2 text-xs font-medium text-slate-500">
            <Home className="w-3.5 h-3.5 text-slate-500" aria-hidden="true" />
            <span>Remote / Unbooked</span>
          </div>
          <div className="mt-1.5 text-2xl font-bold text-slate-700">{summaryCounts.remote}</div>
        </div>
      </section>

      {/* Filters Toolbar */}
      <section className="bg-white rounded-xl border border-slate-200 p-4 flex flex-wrap items-center gap-3">
        <div className="relative flex-1 min-w-[200px]">
          <Search className="w-3.5 h-3.5 text-slate-400 absolute left-3 top-1/2 -translate-y-1/2" aria-hidden="true" />
          <input
            type="text"
            aria-label="Search team members"
            placeholder="Search by name, email, department..."
            value={search}
            onChange={e => setSearch(e.target.value)}
            className="w-full pl-8 pr-3 py-1.5 text-xs border border-slate-300 rounded-lg focus:outline-none focus:ring-1 focus:ring-teal-600"
          />
        </div>

        <div className="flex items-center gap-1">
          <button
            type="button"
            onClick={() => setSelectedDate(prev => addDays(prev, -1))}
            aria-label="Previous day"
            className="p-1.5 rounded-lg border border-slate-300 text-slate-600 hover:bg-slate-50"
          >
            <ChevronLeft className="w-3.5 h-3.5" aria-hidden="true" />
          </button>
          <input
            type="date"
            aria-label="Select date"
            value={selectedDate}
            onChange={e => e.target.value && setSelectedDate(e.target.value)}
            className="px-2.5 py-1.5 text-xs border border-slate-300 rounded-lg focus:outline-none focus:ring-1 focus:ring-teal-600"
          />
          <button
            type="button"
            onClick={() => setSelectedDate(prev => addDays(prev, 1))}
            aria-label="Next day"
            className="p-1.5 rounded-lg border border-slate-300 text-slate-600 hover:bg-slate-50"
          >
            <ChevronRight className="w-3.5 h-3.5" aria-hidden="true" />
          </button>
        </div>

        <select
          aria-label="Filter by office location"
          value={locationFilter}
          onChange={e => setLocationFilter(e.target.value)}
          className="px-2.5 py-1.5 text-xs border border-slate-300 rounded-lg bg-white"
        >
          <option value="all">All Offices</option>
          {locations.map(loc => (
            <option key={loc.id} value={loc.id}>
              {loc.city} Hub
            </option>
          ))}
        </select>

        {tab === 'roster' && (
          <select
            aria-label="Filter by attendance status"
            value={statusFilter}
            onChange={e => setStatusFilter(e.target.value as 'all' | TeamAttendanceStatus)}
            className="px-2.5 py-1.5 text-xs border border-slate-300 rounded-lg bg-white"
          >
            <option value="all">All Statuses</option>
            <option value="in_office">In Office</option>
            <option value="pending_approval">Pending Approval</option>
            <option value="remote">Remote / Unbooked</option>
          </select>
        )}

        {isAdmin && (
          <select
            aria-label="Filter by manager"
            value={managerFilter}
            onChange={e => setManagerFilter(e.target.value)}
            className="px-2.5 py-1.5 text-xs border border-slate-300 rounded-lg bg-white"
          >
            <option value="all">All Staff</option>
            <option value="me">My Direct Reports</option>
            {eligibleManagers
              .filter(m => m.id !== currentUser.id)
              .map(m => (
                <option key={m.id} value={m.id}>
                  Reports to {m.name}
                </option>
              ))}
          </select>
        )}
      </section>

      {/* Roster Tab */}
      {tab === 'roster' ? (
        <section aria-label="Team roster">
          {teamError && (
            <div role="alert" className="mb-4 p-3 rounded-lg border border-rose-200 bg-rose-50 text-xs text-rose-800 flex items-center gap-2">
              <AlertCircle className="w-4 h-4 shrink-0" aria-hidden="true" />
              <span>{teamError}</span>
            </div>
          )}

          {isLoadingTeam ? (
            <div className="bg-white rounded-xl border border-slate-200 py-12 flex items-center justify-center gap-2 text-xs text-slate-500">
              <RefreshCw className="w-4 h-4 animate-spin" aria-hidden="true" />
              <span>Loading team roster...</span>
            </div>
          ) : team.length === 0 ? (
            <div className="bg-white rounded-xl border border-slate-200 py-12 text-center space-y-2">
              <Users className="w-7 h-7 text-slate-300 mx-auto" aria-hidden="true" />
              <p className="text-sm font-semibold text-slate-700">No team members found</p>
              <p className="text-xs text-slate-500">
                {isAdmin
                  ? 'Try adjusting your filters or assigning direct reports in Office Management.'
                  : 'Ask an Office Admin to assign direct reports to your account.'}
              </p>
            </div>
          ) : (
            <div className="grid grid-cols-1 md:grid-cols-2 lg:grid-cols-3 gap-4">
              {team.map(member => {
                const statusBadge =
                  member.attendanceStatus === 'in_office'
                    ? 'bg-emerald-50 text-emerald-800 border-emerald-200'
                    : member.attendanceStatus === 'pending_approval'
                    ? 'bg-amber-50 text-amber-900 border-amber-200'
                    : 'bg-slate-50 text-slate-600 border-slate-200';
                const statusText =
                  member.attendanceStatus === 'in_office'
                    ? 'In Office'
                    : member.attendanceStatus === 'pending_approval'
                    ? 'Pending Approval'
                    : 'Remote / Unbooked';

                return (
                  <article
                    key={member.id}
                    className="bg-white rounded-xl border border-slate-200 p-5 shadow-xs flex flex-col justify-between gap-4"
                  >
                    <div className="space-y-3">
                      <div className="flex items-start justify-between gap-3">
                        <div className="flex items-center gap-3 min-w-0">
                          <div
                            className={`w-10 h-10 rounded-full ${member.avatarColor || 'bg-slate-700'} text-white flex items-center justify-center font-bold text-xs shrink-0`}
                            aria-hidden="true"
                          >
                            {getInitials(member.name)}
                          </div>
                          <div className="min-w-0">
                            <h2 className="text-sm font-semibold text-slate-900 truncate">
                              {member.name}
                            </h2>
                            <p className="text-xs text-slate-600 truncate">{member.jobTitle}</p>
                          </div>
                        </div>
                        <span className="shrink-0 text-[10px] font-semibold px-2 py-0.5 rounded bg-slate-100 text-slate-700">
                          {getRoleDisplayLabel(member.role)}
                        </span>
                      </div>

                      <div className="space-y-1 text-xs text-slate-500">
                        <div className="truncate">{member.department}</div>
                        <div className="flex items-center gap-1.5 text-[11px] text-slate-600 truncate">
                          <Mail className="w-3 h-3 text-slate-400 shrink-0" aria-hidden="true" />
                          <span className="truncate">{member.email}</span>
                        </div>
                      </div>

                      <div className={`px-2.5 py-2 rounded-lg border text-xs space-y-1 ${statusBadge}`}>
                        <div className="font-semibold flex items-center gap-1.5">
                          {member.attendanceStatus === 'in_office' ? (
                            <MapPin className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
                          ) : member.attendanceStatus === 'pending_approval' ? (
                            <Hourglass className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
                          ) : (
                            <Home className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
                          )}
                          <span>{statusText}</span>
                        </div>
                        {member.todayBookings.map(b => (
                          <div key={b.id} className="text-[11px] opacity-90 flex items-center gap-1 truncate">
                            <span className="font-mono font-semibold">{b.deskCode}</span>
                            <span>·</span>
                            <span className="capitalize">{b.slot.replace('_', ' ')}</span>
                            <span>·</span>
                            <span className="truncate">{b.locationName.split('(')[0].trim()}</span>
                          </div>
                        ))}
                      </div>
                    </div>

                    <button
                      type="button"
                      onClick={() => void handleOpenStats(member)}
                      className="w-full inline-flex items-center justify-center gap-1.5 px-3 py-1.5 rounded-lg border border-slate-200 bg-slate-50 hover:bg-slate-100 text-xs font-medium text-slate-700 transition-colors"
                    >
                      <BarChart3 className="w-3.5 h-3.5 text-teal-600" aria-hidden="true" />
                      View Attendance Stats
                    </button>
                  </article>
                );
              })}
            </div>
          )}
        </section>
      ) : (
        /* 7-Day Schedule Grid Tab */
        <section aria-label="Upcoming 7-day team schedule" className="bg-white rounded-xl border border-slate-200 overflow-hidden shadow-xs">
          {scheduleError && (
            <div role="alert" className="m-4 p-3 rounded-lg border border-rose-200 bg-rose-50 text-xs text-rose-800 flex items-center gap-2">
              <AlertCircle className="w-4 h-4 shrink-0" aria-hidden="true" />
              <span>{scheduleError}</span>
            </div>
          )}

          {isLoadingSchedule ? (
            <div className="py-12 flex items-center justify-center gap-2 text-xs text-slate-500">
              <RefreshCw className="w-4 h-4 animate-spin" aria-hidden="true" />
              <span>Loading 7-day team schedule...</span>
            </div>
          ) : team.length === 0 ? (
            <div className="py-12 text-center text-xs text-slate-500">
              No team members match the current filters.
            </div>
          ) : (
            <div className="overflow-x-auto">
              <table className="w-full text-left border-collapse min-w-[780px]">
                <thead>
                  <tr className="bg-slate-50 border-b border-slate-200 text-[11px] font-semibold text-slate-600">
                    <th className="py-3 px-4 w-52">Team Member</th>
                    {weekDates.map(date => {
                      const { weekday, dayLabel } = formatShortDay(date);
                      return (
                        <th key={date} className="py-3 px-2 text-center border-l border-slate-200">
                          <div>{weekday}</div>
                          <div className="text-[10px] font-normal text-slate-500">{dayLabel}</div>
                        </th>
                      );
                    })}
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-100 text-xs">
                  {team.map(member => (
                    <tr key={member.id} className="hover:bg-slate-50/50">
                      <td className="py-3 px-4">
                        <div className="font-semibold text-slate-900">{member.name}</div>
                        <div className="text-[11px] text-slate-500 truncate">{member.department}</div>
                      </td>
                      {weekDates.map(date => {
                        const dayBookings = bookingsByUserAndDate.get(`${member.id}::${date}`) ?? [];
                        return (
                          <td key={date} className="py-2.5 px-2 border-l border-slate-100 align-top">
                            {dayBookings.length === 0 ? (
                              <div className="text-center text-[10px] text-slate-300 py-1">—</div>
                            ) : (
                              <div className="space-y-1">
                                {dayBookings.map(b => (
                                  <div
                                    key={b.id}
                                    className={`px-1.5 py-1 rounded border text-[10px] leading-tight ${
                                      b.status === 'pending_approval'
                                        ? 'bg-amber-50 text-amber-900 border-amber-200'
                                        : 'bg-emerald-50 text-emerald-900 border-emerald-200'
                                    }`}
                                    title={`${b.locationName} · ${b.floorName} · ${b.status.replace('_', ' ')}`}
                                  >
                                    <div className="font-mono font-semibold">{b.deskCode}</div>
                                    <div className="capitalize opacity-85">{b.slot.replace('_', ' ')}</div>
                                  </div>
                                ))}
                              </div>
                            )}
                          </td>
                        );
                      })}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      )}

      {/* Individual Stats Modal */}
      {statsMember && (
        <div
          role="dialog"
          aria-modal="true"
          aria-labelledby="member-stats-title"
          className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/50 backdrop-blur-xs p-4"
        >
          <div className="bg-white rounded-xl shadow-2xl border border-slate-200 w-full max-w-md overflow-hidden">
            <div className="flex items-center justify-between px-5 py-4 border-b border-slate-100">
              <div>
                <h3 id="member-stats-title" className="text-sm font-bold text-slate-900">
                  {statsMember.name} — Attendance Stats
                </h3>
                <p className="text-[11px] text-slate-500">{statsMember.email}</p>
              </div>
              <button
                type="button"
                aria-label="Close stats modal"
                onClick={() => setStatsMember(null)}
                className="p-1 rounded-md text-slate-400 hover:text-slate-700 hover:bg-slate-100"
              >
                <X className="w-4 h-4" aria-hidden="true" />
              </button>
            </div>

            <div className="p-5">
              {isLoadingStats ? (
                <div className="py-8 flex items-center justify-center gap-2 text-xs text-slate-500">
                  <RefreshCw className="w-4 h-4 animate-spin" aria-hidden="true" />
                  <span>Loading stats...</span>
                </div>
              ) : statsError ? (
                <div className="p-3 rounded-lg bg-rose-50 border border-rose-200 text-xs text-rose-800">
                  {statsError}
                </div>
              ) : memberStats ? (
                <div className="grid grid-cols-2 gap-3 text-xs">
                  <div className="p-3 rounded-lg bg-slate-50 border border-slate-200">
                    <div className="text-slate-500">Days in Office (Month)</div>
                    <div className="text-xl font-bold text-slate-900 mt-1">
                      {memberStats.daysInOfficeThisMonth}
                    </div>
                  </div>
                  <div className="p-3 rounded-lg bg-slate-50 border border-slate-200">
                    <div className="text-slate-500">Upcoming Bookings</div>
                    <div className="text-xl font-bold text-emerald-700 mt-1">
                      {memberStats.upcomingCount}
                    </div>
                  </div>
                  <div className="p-3 rounded-lg bg-slate-50 border border-slate-200">
                    <div className="text-slate-500">Completed / Checked In</div>
                    <div className="text-xl font-bold text-slate-900 mt-1">
                      {memberStats.completedCount}
                    </div>
                  </div>
                  <div className="p-3 rounded-lg bg-slate-50 border border-slate-200">
                    <div className="text-slate-500">Cancelled ({memberStats.cancellationRate}%)</div>
                    <div className="text-xl font-bold text-slate-700 mt-1">
                      {memberStats.cancelledCount}
                    </div>
                  </div>
                  <div className="p-3 rounded-lg bg-slate-50 border border-slate-200">
                    <div className="text-slate-500 flex items-center gap-1">
                      <Clock className="w-3 h-3" aria-hidden="true" />
                      <span>Preferred Slot</span>
                    </div>
                    <div className="text-sm font-bold text-slate-900 capitalize mt-1">
                      {memberStats.preferredSlot.replace('_', ' ')}
                    </div>
                  </div>
                  <div className="p-3 rounded-lg bg-slate-50 border border-slate-200">
                    <div className="text-slate-500">Most Common Desk</div>
                    <div className="text-sm font-bold text-slate-900 font-mono mt-1">
                      {memberStats.mostCommonDesk?.deskCode ?? 'None yet'}
                    </div>
                  </div>
                </div>
              ) : null}
            </div>
          </div>
        </div>
      )}
    </div>
  );
};
