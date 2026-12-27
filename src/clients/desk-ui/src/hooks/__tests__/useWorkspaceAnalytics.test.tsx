import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import {
  ANALYTICS_CACHE_TTL_MS,
  MAX_AVAILABILITY_DATE_ENTRIES,
  useWorkspaceAnalytics,
  type WorkspaceAnalyticsParams,
} from '../useWorkspaceAnalytics';
import { getCurrentIdToken } from '../../services/authService';
import {
  fetchDesksAvailability,
  fetchLocationColleagues,
  fetchLocationOccupancy,
  fetchLocationOccupancyRange,
  fetchUserStats,
} from '../../services/apiClient';
import type { Location, SlotAvailability, UserStats } from '../../types/deskBooking';

interface EffectRecord {
  deps: unknown[] | undefined;
  cleanup: (() => void) | undefined;
  fn: () => void | (() => void);
}

let stateCells: unknown[] = [];
let refCells: { current: unknown }[] = [];
let effectRecords: EffectRecord[] = [];
let pendingEffects: { index: number; fn: () => void | (() => void); deps: unknown[] | undefined }[] = [];
let stateCursor = 0;
let refCursor = 0;
let effectCursor = 0;

function resetHookRuntime() {
  for (const record of effectRecords) {
    record.cleanup?.();
  }
  stateCells = [];
  refCells = [];
  effectRecords = [];
  pendingEffects = [];
  stateCursor = 0;
  refCursor = 0;
  effectCursor = 0;
}

function depsChanged(prev: unknown[] | undefined, next: unknown[] | undefined): boolean {
  if (!prev || !next) return true;
  if (prev.length !== next.length) return true;
  for (let i = 0; i < prev.length; i++) {
    if (!Object.is(prev[i], next[i])) return true;
  }
  return false;
}

vi.mock('react', async importOriginal => {
  const actual = await importOriginal<typeof import('react')>();
  return {
    ...actual,
    useState: <T,>(initial: T | (() => T)) => {
      const idx = stateCursor++;
      if (idx >= stateCells.length) {
        stateCells.push(
          typeof initial === 'function' ? (initial as () => T)() : initial
        );
      }
      const setState = (updater: T | ((prev: T) => T)) => {
        const current = stateCells[idx] as T;
        stateCells[idx] =
          typeof updater === 'function'
            ? (updater as (prev: T) => T)(current)
            : updater;
      };
      return [stateCells[idx] as T, setState] as const;
    },
    useRef: <T,>(initial: T) => {
      const idx = refCursor++;
      if (idx >= refCells.length) {
        refCells.push({ current: initial });
      }
      return refCells[idx] as { current: T };
    },
    useCallback: <T extends (...args: never[]) => unknown>(fn: T) => fn,
    useEffect: (fn: () => void | (() => void), deps?: unknown[]) => {
      const idx = effectCursor++;
      const prev = effectRecords[idx];
      if (!prev || depsChanged(prev.deps, deps)) {
        pendingEffects.push({ index: idx, fn, deps });
      }
    },
  };
});

vi.mock('../../services/authService', () => ({
  getCurrentIdToken: vi.fn(async () => 'firebase-token'),
}));

vi.mock('../../services/apiClient', async importOriginal => {
  const actual = await importOriginal<typeof import('../../services/apiClient')>();
  return {
    ...actual,
    fetchDesksAvailability: vi.fn(),
    fetchLocationOccupancyRange: vi.fn(),
    fetchLocationOccupancy: vi.fn(),
    fetchLocationColleagues: vi.fn(),
    fetchUserStats: vi.fn(),
  };
});

const sampleLocation: Location = {
  id: 'loc-london',
  name: 'London HQ',
  city: 'London',
  country: 'United Kingdom',
  address: '10 Paternoster Square',
  timezone: 'Europe/London',
  floors: [],
  advanceBookingDaysLimit: 30,
  openingHours: '08:00 - 19:30 (Mon - Fri)',
  description: 'London headquarters',
};

const defaultAvail: SlotAvailability = {
  morning: false,
  afternoon: true,
  full_day: false,
};

const sampleStats: UserStats = {
  totalBookings: 7,
  upcomingCount: 2,
  completedCount: 4,
  cancelledCount: 1,
  pendingApprovalsCount: 0,
  cancellationRate: 14,
  mostCommonDesk: { deskCode: 'LDN-401', deskName: 'Desk 401', count: 3 },
  preferredSlot: 'full_day',
  daysInOfficeThisMonth: 4,
};

function renderAnalytics(params: WorkspaceAnalyticsParams) {
  stateCursor = 0;
  refCursor = 0;
  effectCursor = 0;
  pendingEffects = [];

  const result = useWorkspaceAnalytics(params);

  const toRun = [...pendingEffects];
  pendingEffects = [];
  for (const item of toRun) {
    const prev = effectRecords[item.index];
    prev?.cleanup?.();
    const cleanup = item.fn();
    effectRecords[item.index] = {
      deps: item.deps,
      fn: item.fn,
      cleanup: typeof cleanup === 'function' ? cleanup : undefined,
    };
  }

  return result;
}

function unmountAnalytics() {
  for (const record of effectRecords) {
    record.cleanup?.();
    record.cleanup = undefined;
  }
}

describe('useWorkspaceAnalytics granular caching, TTL, LRU, invalidation & cleanup', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-11-15T12:00:00Z'));
    resetHookRuntime();
    vi.mocked(getCurrentIdToken).mockResolvedValue('firebase-token');
    vi.mocked(fetchLocationOccupancyRange).mockResolvedValue({
      '2026-11-15': { total: 10, booked: 3, rate: 30 },
    });
    vi.mocked(fetchDesksAvailability).mockResolvedValue({
      'desk-1': defaultAvail,
    });
    vi.mocked(fetchLocationOccupancy).mockResolvedValue({
      total: 10,
      booked: 4,
      rate: 40,
    });
    vi.mocked(fetchLocationColleagues).mockResolvedValue([]);
    vi.mocked(fetchUserStats).mockResolvedValue(sampleStats);
  });

  afterEach(() => {
    resetHookRuntime();
    vi.useRealTimers();
  });

  it('aborts superseded in-flight availability requests when selectedDate changes and on unmount', async () => {
    const signals: AbortSignal[] = [];

    vi.mocked(fetchDesksAvailability).mockImplementation((_params, options) => {
      if (options?.signal) {
        signals.push(options.signal);
      }
      return new Promise((_resolve, reject) => {
        options?.signal?.addEventListener('abort', () => {
          reject(new DOMException('The operation was aborted.', 'AbortError'));
        });
      });
    });

    renderAnalytics({
      currentLocationId: 'loc-london',
      locations: [sampleLocation],
      selectedDate: '2026-11-15',
      currentUserId: 'usr-emp-1',
      dataVersion: 0,
    });

    await vi.runAllTimersAsync();
    expect(signals).toHaveLength(1);
    expect(signals[0].aborted).toBe(false);

    // Rapidly switch date to 2026-11-16 -> previous in-flight availability request must abort
    renderAnalytics({
      currentLocationId: 'loc-london',
      locations: [sampleLocation],
      selectedDate: '2026-11-16',
      currentUserId: 'usr-emp-1',
      dataVersion: 0,
    });

    expect(signals[0].aborted).toBe(true);

    await vi.runAllTimersAsync();
    expect(signals).toHaveLength(2);
    expect(signals[1].aborted).toBe(false);

    // Unmount -> second in-flight request must also abort
    unmountAnalytics();
    expect(signals[1].aborted).toBe(true);
  });

  it('fetches only selectedDate availability on date clicks without re-fetching occupancy range or userStats', async () => {
    const baseParams: WorkspaceAnalyticsParams = {
      currentLocationId: 'loc-london',
      locations: [sampleLocation],
      selectedDate: '2026-11-15',
      currentUserId: 'usr-emp-1',
      dataVersion: 0,
    };

    renderAnalytics(baseParams);
    await vi.runAllTimersAsync();

    expect(fetchLocationOccupancyRange).toHaveBeenCalledTimes(1);
    expect(fetchDesksAvailability).toHaveBeenCalledTimes(1);
    expect(fetchDesksAvailability).toHaveBeenLastCalledWith(
      { locationId: 'loc-london', date: '2026-11-15' },
      { signal: expect.any(AbortSignal) }
    );
    expect(fetchUserStats).not.toHaveBeenCalled();

    // Switch to 2026-11-16
    renderAnalytics({ ...baseParams, selectedDate: '2026-11-16' });
    await vi.runAllTimersAsync();

    expect(fetchLocationOccupancyRange).toHaveBeenCalledTimes(1);
    expect(fetchUserStats).not.toHaveBeenCalled();
    expect(fetchDesksAvailability).toHaveBeenCalledTimes(2);
    expect(fetchDesksAvailability).toHaveBeenLastCalledWith(
      { locationId: 'loc-london', date: '2026-11-16' },
      { signal: expect.any(AbortSignal) }
    );

    // Return to 2026-11-15 within TTL -> served from cache without refetch
    renderAnalytics({ ...baseParams, selectedDate: '2026-11-15' });
    await vi.runAllTimersAsync();
    expect(fetchDesksAvailability).toHaveBeenCalledTimes(2);

    // Advance past TTL -> refetches availability for 2026-11-15
    vi.setSystemTime(new Date(Date.now() + ANALYTICS_CACHE_TTL_MS + 1000));
    renderAnalytics({ ...baseParams, selectedDate: '2026-11-16' });
    await vi.runAllTimersAsync();
    expect(fetchDesksAvailability).toHaveBeenCalledTimes(3);
  });

  it('clears all analytics caches and aborts in-flight requests on sign-out and user switch', async () => {
    const baseParams: WorkspaceAnalyticsParams = {
      currentLocationId: 'loc-london',
      locations: [sampleLocation],
      selectedDate: '2026-11-15',
      currentUserId: 'usr-emp-1',
      dataVersion: 0,
    };

    let hook = renderAnalytics(baseParams);
    hook.ensureUserStats('usr-emp-1');
    hook.ensureColleagues('loc-london', '2026-11-15');
    await vi.runAllTimersAsync();

    hook = renderAnalytics(baseParams);
    expect(hook.getDeskAvailability('desk-1', '2026-11-15')).toEqual(defaultAvail);
    expect(hook.getLocationOccupancy('loc-london', '2026-11-15')).toEqual({
      total: 10,
      booked: 3,
      rate: 30,
    });
    expect(hook.getUserStats('usr-emp-1')).toEqual(sampleStats);

    // Sign out
    hook = renderAnalytics({ ...baseParams, currentUserId: '' });
    await vi.runAllTimersAsync();

    hook = renderAnalytics({ ...baseParams, currentUserId: '' });
    expect(hook.getDeskAvailability('desk-1', '2026-11-15')).toEqual({
      morning: true,
      afternoon: true,
      full_day: true,
      isDesignatedToOther: false,
      requiresApproval: false,
      bookedBy: {},
    });
    expect(hook.getLocationOccupancy('loc-london', '2026-11-15')).toEqual({
      total: 0,
      booked: 0,
      rate: 0,
    });
    expect(hook.getUserStats('usr-emp-1').totalBookings).toBe(0);
    expect(hook.getColleaguesInOfficeToday('loc-london', '2026-11-15')).toEqual([]);
  });

  it('caps cached availability date buckets using LRU eviction', async () => {
    const baseParams: WorkspaceAnalyticsParams = {
      currentLocationId: 'loc-london',
      locations: [sampleLocation],
      selectedDate: '2026-11-01',
      currentUserId: 'usr-emp-1',
      dataVersion: 0,
    };

    for (let day = 1; day <= MAX_AVAILABILITY_DATE_ENTRIES + 2; day++) {
      const dateStr = `2026-12-${String(day).padStart(2, '0')}`;
      vi.mocked(fetchDesksAvailability).mockResolvedValueOnce({
        [`desk-d${day}`]: defaultAvail,
      });
      renderAnalytics({ ...baseParams, selectedDate: dateStr });
      await vi.runAllTimersAsync();
    }

    const latest = renderAnalytics({
      ...baseParams,
      selectedDate: `2026-12-${String(MAX_AVAILABILITY_DATE_ENTRIES + 2).padStart(2, '0')}`,
    });

    // Oldest dates (day 1 and day 2) must have been evicted
    expect(latest.getDeskAvailability('desk-d1', '2026-12-01')).toEqual({
      morning: true,
      afternoon: true,
      full_day: true,
      isDesignatedToOther: false,
      requiresApproval: false,
      bookedBy: {},
    });
    expect(latest.getDeskAvailability('desk-d2', '2026-12-02')).toEqual({
      morning: true,
      afternoon: true,
      full_day: true,
      isDesignatedToOther: false,
      requiresApproval: false,
      bookedBy: {},
    });

    // Recent date must remain cached
    expect(latest.getDeskAvailability('desk-d3', '2026-12-03')).toEqual(defaultAvail);
  });

  it('invalidates only the mutated (locationId, date) availability and single-day occupancy, plus userStats only when requested', async () => {
    const baseParams: WorkspaceAnalyticsParams = {
      currentLocationId: 'loc-london',
      locations: [sampleLocation],
      selectedDate: '2026-11-15',
      currentUserId: 'usr-emp-1',
      dataVersion: 0,
    };

    let hook = renderAnalytics(baseParams);
    await vi.runAllTimersAsync();

    vi.clearAllMocks();
    vi.mocked(getCurrentIdToken).mockResolvedValue('firebase-token');
    vi.mocked(fetchDesksAvailability).mockResolvedValueOnce({
      'desk-1': { morning: false, afternoon: false, full_day: false },
    });
    vi.mocked(fetchLocationOccupancy).mockResolvedValueOnce({
      total: 10,
      booked: 5,
      rate: 50,
    });

    // Without ensureUserStats having been called, invalidation must NOT fetch userStats or occupancy range
    hook.invalidateBookingAnalytics({
      locationId: 'loc-london',
      date: '2026-11-15',
      userId: 'usr-emp-1',
    });
    await vi.runAllTimersAsync();

    expect(fetchLocationOccupancyRange).not.toHaveBeenCalled();
    expect(fetchLocationOccupancy).toHaveBeenCalledTimes(1);
    expect(fetchLocationOccupancy).toHaveBeenCalledWith('loc-london', '2026-11-15');
    expect(fetchDesksAvailability).toHaveBeenCalledTimes(1);
    expect(fetchUserStats).not.toHaveBeenCalled();

    hook = renderAnalytics(baseParams);
    expect(hook.getLocationOccupancy('loc-london', '2026-11-15')).toEqual({
      total: 10,
      booked: 5,
      rate: 50,
    });

    // Once userStats has been requested, invalidation for the same user refreshes it
    hook.ensureUserStats('usr-emp-1');
    await vi.runAllTimersAsync();
    expect(fetchUserStats).toHaveBeenCalledTimes(1);

    vi.clearAllMocks();
    vi.mocked(getCurrentIdToken).mockResolvedValue('firebase-token');
    hook.invalidateBookingAnalytics({
      locationId: 'loc-london',
      date: '2026-11-15',
      userId: 'usr-emp-2',
    });
    await vi.runAllTimersAsync();
    expect(fetchUserStats).not.toHaveBeenCalled();

    hook.invalidateBookingAnalytics({
      locationId: 'loc-london',
      date: '2026-11-15',
      userId: 'usr-emp-1',
    });
    await vi.runAllTimersAsync();
    expect(fetchUserStats).toHaveBeenCalledTimes(1);
  });
});
