import { describe, it, expect, vi, beforeEach } from 'vitest';
import {
  ADMIN_TABLE_PAGE_SIZE,
  useAdminBookingsQuery,
  useAdminDesksQuery,
  useDailyOccupancyReport,
} from '../useAdminQueries';
import { getCurrentIdToken } from '../../services/authService';
import {
  fetchBookingsPage,
  fetchDailyOccupancyReport,
  fetchDesksPage,
} from '../../services/apiClient';

interface EffectRecord {
  deps: unknown[] | undefined;
  cleanup: (() => void) | undefined;
}

let stateCells: unknown[] = [];
let effectRecords: EffectRecord[] = [];
let pendingEffects: { index: number; fn: () => void | (() => void); deps: unknown[] | undefined }[] = [];
let stateCursor = 0;
let effectCursor = 0;

function resetHookRuntime() {
  for (const record of effectRecords) {
    record.cleanup?.();
  }
  stateCells = [];
  effectRecords = [];
  pendingEffects = [];
  stateCursor = 0;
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

async function flushEffects() {
  const queue = pendingEffects.splice(0, pendingEffects.length);
  for (const entry of queue) {
    effectRecords[entry.index]?.cleanup?.();
    const cleanup = entry.fn();
    effectRecords[entry.index] = {
      deps: entry.deps,
      cleanup: typeof cleanup === 'function' ? cleanup : undefined,
    };
  }
  await Promise.resolve();
  await Promise.resolve();
  await Promise.resolve();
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
    fetchBookingsPage: vi.fn(),
    fetchDesksPage: vi.fn(),
    fetchDailyOccupancyReport: vi.fn(),
  };
});

function renderHook<T>(fn: () => T): T {
  stateCursor = 0;
  effectCursor = 0;
  return fn();
}

describe('useAdminQueries', () => {
  beforeEach(() => {
    resetHookRuntime();
    vi.clearAllMocks();
    vi.mocked(getCurrentIdToken).mockResolvedValue('firebase-token');
  });

  it('useAdminBookingsQuery requests server-side page with filters and no 90-day cutoff', async () => {
    vi.mocked(fetchBookingsPage).mockResolvedValueOnce({
      items: [],
      totalCount: 120,
      hasMore: true,
      nextCursor: 'cur-2',
    });

    renderHook(() =>
      useAdminBookingsQuery({
        enabled: true,
        locationId: 'loc-london',
        status: 'confirmed',
        date: '2025-01-10',
        search: 'sarah',
        page: 2,
      })
    );
    await flushEffects();

    expect(fetchBookingsPage).toHaveBeenCalledWith(
      {
        locationId: 'loc-london',
        status: 'confirmed',
        date: '2025-01-10',
        search: 'sarah',
        limit: ADMIN_TABLE_PAGE_SIZE,
        offset: ADMIN_TABLE_PAGE_SIZE,
      },
      { signal: expect.any(AbortSignal) }
    );

    const updated = renderHook(() =>
      useAdminBookingsQuery({
        enabled: true,
        locationId: 'loc-london',
        status: 'confirmed',
        date: '2025-01-10',
        search: 'sarah',
        page: 2,
      })
    );
    expect(updated.data?.totalCount).toBe(120);
    expect(updated.isLoading).toBe(false);
    expect(updated.error).toBeNull();
  });

  it('useAdminDesksQuery requests paginated desk inventory and aborts on unmount', async () => {
    let capturedSignal: AbortSignal | null | undefined;
    vi.mocked(fetchDesksPage).mockImplementationOnce(async (_params, opts) => {
      capturedSignal = opts?.signal;
      return {
        items: [],
        totalCount: 55,
        hasMore: true,
        nextCursor: null,
      };
    });

    renderHook(() =>
      useAdminDesksQuery({
        enabled: true,
        locationId: 'all',
        allocationType: 'requires_approval',
        search: '401',
        page: 1,
      })
    );
    await flushEffects();

    expect(fetchDesksPage).toHaveBeenCalledWith(
      {
        locationId: undefined,
        allocationType: 'requires_approval',
        search: '401',
        limit: ADMIN_TABLE_PAGE_SIZE,
        offset: 0,
      },
      { signal: expect.any(AbortSignal) }
    );
    expect(capturedSignal?.aborted).toBe(false);

    resetHookRuntime();
    expect(capturedSignal?.aborted).toBe(true);
  });

  it('useDailyOccupancyReport skips disabled or inverted ranges and loads authoritative report', async () => {
    renderHook(() =>
      useDailyOccupancyReport({
        enabled: false,
        startDate: '2026-01-01',
        endDate: '2026-01-31',
      })
    );
    await flushEffects();
    expect(fetchDailyOccupancyReport).not.toHaveBeenCalled();

    renderHook(() =>
      useDailyOccupancyReport({
        enabled: true,
        startDate: '2026-02-10',
        endDate: '2026-02-01',
      })
    );
    await flushEffects();
    expect(fetchDailyOccupancyReport).not.toHaveBeenCalled();

    vi.mocked(fetchDailyOccupancyReport).mockResolvedValueOnce({
      rows: [],
      avgOccupancy: 42,
      totalBookings: 10,
      uniqueEmployees: 4,
      totalCancellations: 1,
    });

    renderHook(() =>
      useDailyOccupancyReport({
        enabled: true,
        locationId: 'all',
        startDate: '2026-01-01',
        endDate: '2026-01-31',
      })
    );
    await flushEffects();

    expect(fetchDailyOccupancyReport).toHaveBeenCalledWith(
      {
        startDate: '2026-01-01',
        endDate: '2026-01-31',
        locationId: undefined,
      },
      { signal: expect.any(AbortSignal) }
    );

    const updated = renderHook(() =>
      useDailyOccupancyReport({
        enabled: true,
        locationId: 'all',
        startDate: '2026-01-01',
        endDate: '2026-01-31',
      })
    );
    expect(updated.data?.avgOccupancy).toBe(42);
  });
});
