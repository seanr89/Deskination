import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { useWorkspaceAnalytics, type WorkspaceAnalyticsParams } from '../useWorkspaceAnalytics';
import { getCurrentIdToken } from '../../services/authService';
import { fetchWorkspaceAnalytics } from '../../services/apiClient';
import type { Location } from '../../types/deskBooking';

let capturedEffect: (() => void | (() => void)) | null = null;
let lastCleanup: (() => void) | undefined;

vi.mock('react', async importOriginal => {
  const actual = await importOriginal<typeof import('react')>();
  return {
    ...actual,
    useState: <T,>(initial: T | (() => T)) => [
      typeof initial === 'function' ? (initial as () => T)() : initial,
      vi.fn(),
    ],
    useCallback: <T extends (...args: never[]) => unknown>(fn: T) => fn,
    useEffect: (effect: () => void | (() => void)) => {
      capturedEffect = effect;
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
    fetchWorkspaceAnalytics: vi.fn(),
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

function runAnalyticsEffect(params: WorkspaceAnalyticsParams) {
  capturedEffect = null;
  useWorkspaceAnalytics(params);
  expect(capturedEffect).not.toBeNull();
  lastCleanup?.();
  const cleanup = capturedEffect!();
  lastCleanup = typeof cleanup === 'function' ? cleanup : undefined;
}

describe('useWorkspaceAnalytics AbortController lifecycle', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.useFakeTimers();
    capturedEffect = null;
    lastCleanup = undefined;
    vi.mocked(getCurrentIdToken).mockResolvedValue('firebase-token');
  });

  afterEach(() => {
    lastCleanup?.();
    lastCleanup = undefined;
    vi.useRealTimers();
  });

  it('aborts superseded in-flight analytics requests when selectedDate changes and on unmount', async () => {
    const signals: AbortSignal[] = [];

    vi.mocked(fetchWorkspaceAnalytics).mockImplementation((_params, options) => {
      if (options?.signal) {
        signals.push(options.signal);
      }
      return new Promise((_resolve, reject) => {
        options?.signal?.addEventListener('abort', () => {
          reject(new DOMException('The operation was aborted.', 'AbortError'));
        });
      });
    });

    // First request for 2026-11-15
    runAnalyticsEffect({
      currentLocationId: 'loc-london',
      locations: [sampleLocation],
      selectedDate: '2026-11-15',
      currentUserId: 'usr-emp-1',
      dataVersion: 0,
    });

    await vi.runAllTimersAsync();
    expect(signals).toHaveLength(1);
    expect(signals[0].aborted).toBe(false);

    // Rapidly switch date to 2026-11-16 -> previous in-flight request must be aborted
    runAnalyticsEffect({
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

    // Unmount -> second in-flight request must also be aborted
    lastCleanup?.();
    lastCleanup = undefined;
    expect(signals[1].aborted).toBe(true);
  });
});
