import React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import {
  DeskBookingProvider,
  useDeskBooking,
  useWorkspaceActions,
  useWorkspaceAnalyticsContext,
  useWorkspaceDataContext,
  useWorkspaceSelection,
  type DeskBookingProviderProps,
} from '../DeskBookingContext';
import { useWorkspaceData } from '../../hooks/useWorkspaceData';
import { loadWorkspaceAnalyticsSnapshot } from '../../hooks/useWorkspaceAnalytics';
import { getCurrentIdToken, subscribeToAuthChanges } from '../../services/authService';
import {
  ApiError,
  createBookingApi,
  approveBookingRequestApi,
  deleteDeskApi,
  fetchBookingsPage,
  fetchLocationFloor,
  fetchLocations,
  fetchUsersPage,
  fetchWorkspaceAnalytics,
  upsertCurrentUser,
  type PaginatedResponse,
} from '../../services/apiClient';
import type { Booking, Desk, Location, User } from '../../types/deskBooking';

let activeStateCells: unknown[] | null = null;
let stateCursor = 0;
let capturedEffects: (() => void | (() => void))[] = [];

vi.mock('react', async importOriginal => {
  const actual = await importOriginal<typeof import('react')>();
  return {
    ...actual,
    useState: <T,>(initial: T | (() => T)) => {
      if (!activeStateCells) {
        return actual.useState(initial);
      }
      const idx = stateCursor++;
      if (idx >= activeStateCells.length) {
        activeStateCells.push(
          typeof initial === 'function' ? (initial as () => T)() : initial
        );
      }
      const setState = (updater: T | ((prev: T) => T)) => {
        if (!activeStateCells) return;
        const current = activeStateCells[idx] as T;
        activeStateCells[idx] =
          typeof updater === 'function'
            ? (updater as (prev: T) => T)(current)
            : updater;
      };
      return [activeStateCells[idx] as T, setState] as const;
    },
    useEffect: (effect: () => void | (() => void)) => {
      if (activeStateCells) {
        capturedEffects.push(effect);
        return;
      }
      return actual.useEffect(effect);
    },
  };
});

vi.mock('../../services/authService', () => ({
  getCurrentIdToken: vi.fn(async () => null),
  subscribeToAuthChanges: vi.fn(() => () => {}),
}));

vi.mock('../../services/apiClient', async importOriginal => {
  const actual = await importOriginal<typeof import('../../services/apiClient')>();
  return {
    ...actual,
    fetchUsers: vi.fn(async () => []),
    fetchUsersPage: vi.fn(async () => ({ items: [], totalCount: 0, hasMore: false, nextCursor: null })),
    fetchLocations: vi.fn(async () => []),
    fetchLocationFloor: vi.fn(async () => null),
    fetchDesks: vi.fn(async () => []),
    fetchDesksPage: vi.fn(async () => ({ items: [], totalCount: 0, hasMore: false, nextCursor: null })),
    fetchBookings: vi.fn(async () => []),
    fetchBookingsPage: vi.fn(async () => ({ items: [], totalCount: 0, hasMore: false, nextCursor: null })),
    fetchDesksAvailability: vi.fn(async () => ({})),
    fetchLocationOccupancy: vi.fn(async () => ({ total: 0, booked: 0, rate: 0 })),
    fetchLocationOccupancyRange: vi.fn(async () => ({})),
    fetchLocationColleagues: vi.fn(async () => []),
    fetchUserStats: vi.fn(async () => ({
      totalBookings: 0,
      upcomingCount: 0,
      completedCount: 0,
      cancelledCount: 0,
      pendingApprovalsCount: 0,
      cancellationRate: 0,
      mostCommonDesk: null,
      preferredSlot: 'balanced' as const,
      daysInOfficeThisMonth: 0,
    })),
    upsertCurrentUser: vi.fn(async () => null),
    createUserApi: vi.fn(async () => null),
    createLocationApi: vi.fn(async () => null),
    updateLocationApi: vi.fn(async () => null),
    deleteLocationApi: vi.fn(async () => {}),
    updateFloorElementsApi: vi.fn(async () => null),
    createDeskApi: vi.fn(async () => null),
    updateDeskApi: vi.fn(async () => null),
    updateDeskAllocationApi: vi.fn(async () => null),
    updateDeskPositionApi: vi.fn(async () => null),
    batchUpdateDeskPositionsApi: vi.fn(async () => {}),
    deleteDeskApi: vi.fn(async () => {}),
    createBookingApi: vi.fn(async () => ({ success: false, message: 'Not configured' })),
    cancelBookingApi: vi.fn(async () => null),
    checkInBookingApi: vi.fn(async () => null),
    approveBookingRequestApi: vi.fn(async () => null),
    rejectBookingRequestApi: vi.fn(async () => null),
    fetchWorkspaceAnalytics: vi.fn(async () => ({
      availabilityByDate: {},
      occupancyByDate: {},
      colleaguesByDate: {},
      userStats: null,
    })),
    resetWorkspaceApi: vi.fn(async () => null),
  };
});

const employeeUser: User = {
  id: 'usr-emp-1',
  name: 'Alex Morgan',
  email: 'alex.morgan@deskination.io',
  role: 'employee',
  department: 'Engineering',
  jobTitle: 'Software Engineer',
  avatarColor: 'bg-indigo-600',
};

const otherUser: User = {
  id: 'usr-emp-2',
  name: 'Jordan Lee',
  email: 'jordan.lee@deskination.io',
  role: 'employee',
  department: 'Product Design',
  jobTitle: 'Product Designer',
  avatarColor: 'bg-emerald-600',
};

const adminUser: User = {
  id: 'usr-admin-1',
  name: 'Elena Rostova',
  email: 'elena.rostova@deskination.io',
  role: 'admin',
  department: 'Workplace Operations',
  jobTitle: 'Office Operations Manager',
  avatarColor: 'bg-blue-700',
};

const londonLocation: Location = {
  id: 'loc-london',
  name: 'London HQ (Bishopsgate)',
  city: 'London',
  country: 'United Kingdom',
  address: '100 Bishopsgate',
  timezone: 'Europe/London',
  advanceBookingDaysLimit: 30,
  openingHours: '08:00 - 19:00',
  description: 'Primary UK office',
  floors: [
    {
      id: 'flr-ldn-4',
      locationId: 'loc-london',
      name: 'Level 4 - Engineering',
      level: 4,
      zones: [],
      elements: [],
    },
  ],
};

function makeDesk(overrides: Partial<Desk> = {}): Desk {
  return {
    id: 'desk-1',
    code: 'LDN-401',
    name: 'Desk 401',
    locationId: 'loc-london',
    floorId: 'flr-ldn-4',
    zoneId: 'zn-1',
    deskType: 'standing',
    allocationType: 'unreserved',
    equipment: ['Dual 27" 4K Displays'],
    status: 'active',
    position: { x: 25, y: 30 },
    ...overrides,
  };
}

function makeBooking(overrides: Partial<Booking> = {}): Booking {
  return {
    id: 'bkg-1',
    deskId: 'desk-1',
    deskCode: 'LDN-401',
    deskName: 'Desk 401',
    locationId: 'loc-london',
    locationName: 'London HQ (Bishopsgate)',
    floorId: 'flr-ldn-4',
    floorName: 'Level 4 - Engineering',
    userId: otherUser.id,
    userName: otherUser.name,
    userEmail: otherUser.email,
    userDepartment: otherUser.department,
    date: '2026-11-15',
    slot: 'full_day',
    status: 'confirmed',
    createdAt: '2026-11-10T09:00:00.000Z',
    ...overrides,
  };
}

function renderProviderAndCapture(
  props: Omit<DeskBookingProviderProps, 'children'> = {}
) {
  let captured: ReturnType<typeof useDeskBooking> | undefined;

  function Consumer() {
    captured = useDeskBooking();
    return <div>ok</div>;
  }

  renderToStaticMarkup(
    <DeskBookingProvider {...props}>
      <Consumer />
    </DeskBookingProvider>
  );

  if (!captured) {
    throw new Error('Failed to capture DeskBookingContext value');
  }

  return captured;
}

describe('DeskBookingContext', () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });

  afterEach(() => {
    vi.useRealTimers();
    activeStateCells = null;
    stateCursor = 0;
    capturedEffects = [];
  });

  describe('Provider & Hook Guard', () => {
    it('throws an explicit error when DeskBooking or split context hooks are called outside DeskBookingProvider', () => {
      const hooks = [
        { name: 'useDeskBooking', fn: useDeskBooking },
        { name: 'useWorkspaceSelection', fn: useWorkspaceSelection },
        { name: 'useWorkspaceDataContext', fn: useWorkspaceDataContext },
        { name: 'useWorkspaceAnalyticsContext', fn: useWorkspaceAnalyticsContext },
        { name: 'useWorkspaceActions', fn: useWorkspaceActions },
      ];

      for (const { name, fn } of hooks) {
        function OutsideConsumer() {
          fn();
          return null;
        }

        expect(() => renderToStaticMarkup(<OutsideConsumer />)).toThrow(
          `${name} must be used within a DeskBookingProvider`
        );
      }
    });

    it('provides split contexts inside DeskBookingProvider matching the facade', () => {
      let selection: ReturnType<typeof useWorkspaceSelection> | undefined;
      let dataCtx: ReturnType<typeof useWorkspaceDataContext> | undefined;
      let analyticsCtx: ReturnType<typeof useWorkspaceAnalyticsContext> | undefined;
      let actionsCtx: ReturnType<typeof useWorkspaceActions> | undefined;

      function SplitConsumer() {
        selection = useWorkspaceSelection();
        dataCtx = useWorkspaceDataContext();
        analyticsCtx = useWorkspaceAnalyticsContext();
        actionsCtx = useWorkspaceActions();
        return <div>ok</div>;
      }

      renderToStaticMarkup(
        <DeskBookingProvider
          initialUsers={[employeeUser]}
          initialCurrentUser={employeeUser}
          initialLocations={[londonLocation]}
        >
          <SplitConsumer />
        </DeskBookingProvider>
      );

      expect(selection?.currentLocationId).toBe('loc-london');
      expect(dataCtx?.currentUser).toEqual(employeeUser);
      expect(typeof analyticsCtx?.ensureUserStats).toBe('function');
      expect(typeof analyticsCtx?.ensureDateAvailability).toBe('function');
      expect(typeof analyticsCtx?.ensureColleagues).toBe('function');
      expect(typeof actionsCtx?.ensureUsersLoaded).toBe('function');
    });

    it('initializes empty default state when no initial props are passed and selects first location/floor when provided', () => {
      const emptyCtx = renderProviderAndCapture();
      expect(emptyCtx.users).toEqual([]);
      expect(emptyCtx.locations).toEqual([]);
      expect(emptyCtx.desks).toEqual([]);
      expect(emptyCtx.bookings).toEqual([]);
      expect(emptyCtx.currentLocationId).toBe('');
      expect(emptyCtx.currentFloorId).toBe('');
      expect(emptyCtx.currentUser.id).toBe('');
      expect(emptyCtx.getDeskAvailability('desk-1', '2026-11-15')).toEqual({
        morning: true,
        afternoon: true,
        full_day: true,
        isDesignatedToOther: false,
        requiresApproval: false,
        bookedBy: {},
      });
      expect(emptyCtx.getLocationOccupancy('loc-london', '2026-11-15')).toEqual({
        total: 0,
        booked: 0,
        rate: 0,
      });
      expect(emptyCtx.getColleaguesInOfficeToday('loc-london', '2026-11-15')).toEqual([]);

      const hydratedCtx = renderProviderAndCapture({
        initialUsers: [employeeUser],
        initialCurrentUser: employeeUser,
        initialLocations: [londonLocation],
        initialDesks: [makeDesk()],
        initialBookings: [],
      });
      expect(hydratedCtx.currentLocationId).toBe('loc-london');
      expect(hydratedCtx.currentFloorId).toBe('flr-ldn-4');
      expect(hydratedCtx.currentUser).toEqual(employeeUser);
    });
  });

  describe('loadWorkspaceAnalyticsSnapshot (backend-sourced domain rules)', () => {
    it('returns null when unauthenticated', async () => {
      vi.mocked(getCurrentIdToken).mockResolvedValueOnce(null);

      const snapshot = await loadWorkspaceAnalyticsSnapshot({
        currentLocationId: 'loc-london',
        advanceBookingDaysLimit: 30,
        selectedDate: '2026-11-15',
        currentUserId: employeeUser.id,
      });

      expect(snapshot).toBeNull();
      expect(fetchWorkspaceAnalytics).not.toHaveBeenCalled();
    });

    it('fetches batch desk availability, occupancy range, colleagues, and user stats in a single consolidated request', async () => {
      vi.useFakeTimers();
      vi.setSystemTime(new Date('2026-11-15T12:00:00'));

      vi.mocked(getCurrentIdToken).mockResolvedValueOnce('jwt-token');
      vi.mocked(fetchWorkspaceAnalytics).mockResolvedValueOnce({
        availabilityByDate: {
          '2026-11-15': {
            'desk-1': {
              morning: false,
              afternoon: true,
              full_day: false,
              isDesignatedToOther: false,
              requiresApproval: false,
              bookedBy: {
                morning: { userName: 'Jordan Lee', department: 'Product Design' },
              },
            },
          },
          '2026-11-16': {
            'desk-1': {
              morning: true,
              afternoon: true,
              full_day: true,
            },
          },
        },
        occupancyByDate: {
          '2026-11-15': { total: 10, booked: 4, rate: 40 },
          '2026-11-16': { total: 10, booked: 2, rate: 20 },
        },
        colleaguesByDate: {
          '2026-11-15': [makeBooking()],
        },
        userStats: {
          totalBookings: 5,
          upcomingCount: 2,
          completedCount: 3,
          cancelledCount: 0,
          pendingApprovalsCount: 0,
          cancellationRate: 0,
          mostCommonDesk: { deskCode: 'LDN-401', deskName: 'Desk 401', count: 4 },
          preferredSlot: 'full_day',
          daysInOfficeThisMonth: 3,
        },
      });

      const snapshot = await loadWorkspaceAnalyticsSnapshot({
        currentLocationId: 'loc-london',
        advanceBookingDaysLimit: 30,
        selectedDate: '2026-11-15',
        currentUserId: employeeUser.id,
      });

      expect(snapshot).not.toBeNull();
      expect(fetchWorkspaceAnalytics).toHaveBeenCalledTimes(1);
      expect(fetchWorkspaceAnalytics).toHaveBeenCalledWith({
        locationId: 'loc-london',
        selectedDate: '2026-11-15',
        todayDate: '2026-11-15',
        advanceDays: 30,
        userId: employeeUser.id,
      });
      expect(snapshot!.availabilityByKey['2026-11-15:desk-1'].morning).toBe(false);
      expect(snapshot!.availabilityByKey['2026-11-16:desk-1'].full_day).toBe(true);
      expect(snapshot!.occupancyByKey['loc-london:2026-11-15']).toEqual({
        total: 10,
        booked: 4,
        rate: 40,
      });
      expect(snapshot!.colleaguesByKey['loc-london:2026-11-15']).toHaveLength(1);
      expect(snapshot!.userStatsByUserId[employeeUser.id].totalBookings).toBe(5);
    });

    it('forwards AbortSignal to fetchWorkspaceAnalytics and skips request when already aborted', async () => {
      vi.mocked(getCurrentIdToken).mockResolvedValue('firebase-token');
      const abortedController = new AbortController();
      abortedController.abort();

      const skipped = await loadWorkspaceAnalyticsSnapshot({
        currentLocationId: 'loc-london',
        advanceBookingDaysLimit: 30,
        selectedDate: '2026-11-15',
        currentUserId: employeeUser.id,
        signal: abortedController.signal,
      });

      expect(skipped).toBeNull();
      expect(fetchWorkspaceAnalytics).not.toHaveBeenCalled();

      const activeController = new AbortController();
      await loadWorkspaceAnalyticsSnapshot({
        currentLocationId: 'loc-london',
        advanceBookingDaysLimit: 30,
        selectedDate: '2026-11-15',
        currentUserId: employeeUser.id,
        signal: activeController.signal,
      });

      expect(fetchWorkspaceAnalytics).toHaveBeenCalledWith(
        expect.objectContaining({ locationId: 'loc-london', selectedDate: '2026-11-15' }),
        { signal: activeController.signal }
      );
    });

    it('bounds initial booking hydration to a 90-day lookback window and coalesces concurrent refreshes', async () => {
      vi.useFakeTimers();
      vi.setSystemTime(new Date('2026-11-15T12:00:00'));

      let resolveBookings!: (value: PaginatedResponse<Booking>) => void;
      vi.mocked(fetchBookingsPage).mockImplementationOnce(
        () =>
          new Promise<PaginatedResponse<Booking>>(resolve => {
            resolveBookings = resolve;
          })
      );

      activeStateCells = [];
      stateCursor = 0;
      const ctx = renderProviderAndCapture({
        initialCurrentUser: employeeUser,
        initialLocations: [londonLocation],
      });

      const p1 = ctx.refreshWorkspace();
      const p2 = ctx.refreshWorkspace();
      expect(fetchLocations).toHaveBeenCalledWith({
        includeElements: false,
        signal: expect.any(AbortSignal),
      });
      expect(fetchUsersPage).not.toHaveBeenCalled();
      expect(fetchBookingsPage).toHaveBeenCalledTimes(1);
      expect(fetchBookingsPage).toHaveBeenCalledWith(
        {
          startDate: '2026-08-17',
          limit: 500,
        },
        { signal: expect.any(AbortSignal) }
      );

      resolveBookings({
        items: [makeBooking({ id: 'bkg-page-1' })],
        totalCount: 2,
        hasMore: true,
        nextCursor: 'cursor-page-2',
      });
      await Promise.all([p1, p2]);

      stateCursor = 0;
      const hydratedCtx = renderProviderAndCapture({
        initialCurrentUser: employeeUser,
        initialLocations: [londonLocation],
      });
      expect(hydratedCtx.bookingsTotalCount).toBe(2);
      expect(hydratedCtx.bookingsHasMore).toBe(true);

      vi.mocked(fetchBookingsPage).mockResolvedValueOnce({
        items: [
          makeBooking({ id: 'bkg-page-1' }), // duplicate should be deduplicated
          makeBooking({ id: 'bkg-page-2' }),
        ],
        totalCount: 2,
        hasMore: false,
        nextCursor: null,
      });

      await hydratedCtx.loadMoreBookings();

      expect(fetchBookingsPage).toHaveBeenLastCalledWith({
        startDate: '2026-08-17',
        limit: 500,
        cursor: 'cursor-page-2',
      });

      stateCursor = 0;
      const afterLoadMoreCtx = renderProviderAndCapture({
        initialCurrentUser: employeeUser,
        initialLocations: [londonLocation],
      });
      expect(afterLoadMoreCtx.bookings.map(b => b.id)).toEqual(['bkg-page-1', 'bkg-page-2']);
      expect(afterLoadMoreCtx.bookingsHasMore).toBe(false);
      expect(afterLoadMoreCtx.bookingsTotalCount).toBe(2);
    });

    it('loads users lazily via ensureUsersLoaded once and clears state on sign-out', async () => {
      let authListener: ((fbUser: unknown) => void) | undefined;
      vi.mocked(subscribeToAuthChanges).mockImplementationOnce(cb => {
        authListener = cb as (fbUser: unknown) => void;
        return () => {};
      });
      vi.mocked(getCurrentIdToken).mockResolvedValue('mock-jwt-token');
      vi.mocked(fetchUsersPage).mockResolvedValueOnce({
        items: [employeeUser, otherUser],
        totalCount: 2,
        hasMore: false,
        nextCursor: null,
      });

      activeStateCells = [];
      capturedEffects = [];
      stateCursor = 0;
      let ctx = renderProviderAndCapture({
        initialCurrentUser: employeeUser,
        initialLocations: [londonLocation],
        initialBookings: [makeBooking()],
      });

      // Run effects to subscribe auth listener
      for (const eff of capturedEffects) {
        eff();
      }
      expect(fetchUsersPage).not.toHaveBeenCalled();

      await ctx.ensureUsersLoaded();
      expect(fetchUsersPage).toHaveBeenCalledTimes(1);
      await ctx.ensureUsersLoaded();
      expect(fetchUsersPage).toHaveBeenCalledTimes(1);

      stateCursor = 0;
      ctx = renderProviderAndCapture({
        initialCurrentUser: employeeUser,
        initialLocations: [londonLocation],
        initialBookings: [makeBooking()],
      });
      expect(ctx.users.map(u => u.id)).toEqual([employeeUser.id, otherUser.id]);

      // Sign-out must clear users, currentUser, and bookings
      expect(authListener).toBeDefined();
      authListener!(null);

      stateCursor = 0;
      ctx = renderProviderAndCapture({
        initialCurrentUser: employeeUser,
        initialLocations: [londonLocation],
        initialBookings: [makeBooking()],
      });
      expect(ctx.currentUser.id).toBe('');
      expect(ctx.users).toEqual([]);
      expect(ctx.bookings).toEqual([]);
      expect(ctx.bookingsTotalCount).toBe(0);
    });

    it('loads floor elements lazily via ensureFloorLoaded once per floor and handles directory users without email in upsertUser', async () => {
      vi.mocked(getCurrentIdToken).mockResolvedValue('mock-jwt-token');
      const summaryLocation: Location = {
        ...londonLocation,
        floors: [
          {
            id: 'flr-ldn-4',
            locationId: 'loc-london',
            name: 'Level 4 - Engineering',
            level: 4,
            zones: [],
          },
        ],
      };
      const hydratedFloor = {
        ...summaryLocation.floors[0],
        elements: [
          {
            id: 'elem-1',
            name: 'Meeting Room',
            type: 'room' as const,
            x: 10,
            y: 10,
            width: 20,
            height: 20,
          },
        ],
      };
      vi.mocked(fetchLocationFloor).mockResolvedValueOnce(hydratedFloor);
      vi.mocked(upsertCurrentUser).mockResolvedValueOnce(employeeUser);

      activeStateCells = [];
      stateCursor = 0;
      let ctx = renderProviderAndCapture({
        initialUsers: [
          {
            id: 'usr-dir-only',
            name: 'Directory Only User',
            role: 'employee',
            department: 'Design',
            jobTitle: 'Designer',
            avatarColor: 'bg-slate-600',
          },
        ],
        initialCurrentUser: employeeUser,
        initialLocations: [summaryLocation],
      });

      await ctx.ensureFloorLoaded('loc-london', 'flr-ldn-4');
      await ctx.ensureFloorLoaded('loc-london', 'flr-ldn-4');
      expect(fetchLocationFloor).toHaveBeenCalledTimes(1);
      expect(fetchLocationFloor).toHaveBeenCalledWith('loc-london', 'flr-ldn-4', {
        signal: expect.any(AbortSignal),
      });

      stateCursor = 0;
      ctx = renderProviderAndCapture({
        initialCurrentUser: employeeUser,
        initialLocations: [summaryLocation],
      });
      expect(ctx.locations[0].floors[0].elements).toEqual(hydratedFloor.elements);

      // Must not throw when comparing against a directory user with undefined email
      expect(() => ctx.upsertUser(employeeUser)).not.toThrow();
    });

    it('does not bump dataVersion when upsertUser returns unchanged analytics-relevant fields', async () => {
      vi.mocked(getCurrentIdToken).mockResolvedValue('mock-jwt-token');
      vi.mocked(upsertCurrentUser).mockResolvedValueOnce({
        ...employeeUser,
        jobTitle: 'Staff Software Engineer',
      });

      activeStateCells = [];
      capturedEffects = [];
      const renderData = () => {
        stateCursor = 0;
        let captured!: ReturnType<typeof useWorkspaceData>;
        function Harness() {
          captured = useWorkspaceData({
            initialCurrentUser: employeeUser,
            initialLocations: [londonLocation],
          });
          return null;
        }
        renderToStaticMarkup(<Harness />);
        return captured;
      };

      let data = renderData();
      expect(data.dataVersion).toBe(0);

      data.upsertUser({
        ...employeeUser,
        jobTitle: 'Staff Software Engineer',
      });
      await new Promise(resolve => setTimeout(resolve, 0));

      data = renderData();
      expect(data.currentUser.jobTitle).toBe('Staff Software Engineer');
      expect(data.dataVersion).toBe(0);

      // Material change (department change) MUST bump dataVersion
      vi.mocked(upsertCurrentUser).mockResolvedValueOnce({
        ...employeeUser,
        department: 'Platform',
      });
      data.upsertUser({
        ...employeeUser,
        department: 'Platform',
      });
      await new Promise(resolve => setTimeout(resolve, 0));

      data = renderData();
      expect(data.dataVersion).toBe(1);
    });
  });

  describe('async bookDesk & requestDeskBooking (backend authoritative)', () => {
    function createStatefulHarness(props: Omit<DeskBookingProviderProps, 'children'>) {
      activeStateCells = [];
      const renderPass = () => {
        stateCursor = 0;
        return renderProviderAndCapture(props);
      };
      return { renderPass };
    }

    it('rejects when unauthenticated without invoking createBookingApi', async () => {
      vi.mocked(getCurrentIdToken).mockResolvedValue(null);
      const harness = createStatefulHarness({
        initialCurrentUser: employeeUser,
        initialLocations: [londonLocation],
      });

      const ctx = harness.renderPass();
      const res = await ctx.bookDesk('desk-1', '2026-11-20', 'full_day');

      expect(res).toEqual({
        success: false,
        message: 'Authentication required to book a desk.',
      });
      expect(createBookingApi).not.toHaveBeenCalled();
    });

    it('delegates bookDesk and requestDeskBooking to POST /api/bookings and updates state on 201', async () => {
      vi.mocked(getCurrentIdToken).mockResolvedValue('mock-jwt-token');
      const confirmedBooking = makeBooking({
        id: 'bkg-server-1',
        userId: employeeUser.id,
        date: '2026-11-20',
        slot: 'morning',
        status: 'confirmed',
      });
      const pendingBooking = makeBooking({
        id: 'req-server-2',
        deskId: 'desk-2',
        userId: employeeUser.id,
        date: '2026-11-21',
        slot: 'full_day',
        status: 'pending_approval',
        approvalReason: 'Client demo',
      });

      vi.mocked(createBookingApi)
        .mockResolvedValueOnce({
          success: true,
          message: 'Successfully booked LDN-401 for morning!',
          booking: confirmedBooking,
        })
        .mockResolvedValueOnce({
          success: true,
          message: 'Reservation request submitted!',
          booking: pendingBooking,
        });

      const harness = createStatefulHarness({
        initialCurrentUser: employeeUser,
        initialLocations: [londonLocation],
      });

      let ctx = harness.renderPass();
      const bookRes = await ctx.bookDesk('desk-1', '2026-11-20', 'morning', 'Focus');
      expect(bookRes).toEqual({
        success: true,
        message: 'Successfully booked LDN-401 for morning!',
        booking: confirmedBooking,
      });
      expect(createBookingApi).toHaveBeenNthCalledWith(1, {
        deskId: 'desk-1',
        date: '2026-11-20',
        slot: 'morning',
        notes: 'Focus',
        approvalReason: undefined,
        isApprovalRequest: false,
      });

      ctx = harness.renderPass();
      const reqRes = await ctx.requestDeskBooking('desk-2', '2026-11-21', 'full_day', 'Client demo');
      expect(reqRes).toEqual({
        success: true,
        message: 'Reservation request submitted!',
        booking: pendingBooking,
      });
      expect(createBookingApi).toHaveBeenNthCalledWith(2, {
        deskId: 'desk-2',
        date: '2026-11-21',
        slot: 'full_day',
        notes: 'Client demo',
        approvalReason: 'Client demo',
        isApprovalRequest: true,
      });

      ctx = harness.renderPass();
      expect(ctx.bookings.map(b => b.id)).toEqual(['req-server-2', 'bkg-server-1']);
      expect(ctx.apiError).toBeNull();
    });

    it('surfaces backend ApiError message and leaves bookings unchanged on 409/403 failure', async () => {
      vi.mocked(getCurrentIdToken).mockResolvedValue('mock-jwt-token');
      vi.mocked(createBookingApi).mockRejectedValueOnce(
        new ApiError(
          409,
          'Conflict',
          '{"success":false,"message":"Desk is already reserved for the full day booking."}',
          { success: false, message: 'Desk is already reserved for the full day booking.' },
          'Desk is already reserved for the full day booking.'
        )
      );

      const harness = createStatefulHarness({
        initialCurrentUser: employeeUser,
        initialLocations: [londonLocation],
        initialBookings: [],
      });

      let ctx = harness.renderPass();
      const res = await ctx.bookDesk('desk-1', '2026-11-20', 'full_day');

      expect(res).toEqual({
        success: false,
        message: 'Desk is already reserved for the full day booking.',
      });

      ctx = harness.renderPass();
      expect(ctx.bookings).toEqual([]);
      expect(ctx.apiError).toBe('Desk is already reserved for the full day booking.');
    });
  });

  describe('optimistic mutation rollback & desk deletion cascade', () => {
    function createStatefulHarness(props: Omit<DeskBookingProviderProps, 'children'>) {
      activeStateCells = [];
      const renderPass = () => {
        stateCursor = 0;
        return renderProviderAndCapture(props);
      };
      return { renderPass };
    }

    it('rolls back optimistic approveBookingRequest mutation when the API fails', async () => {
      vi.mocked(getCurrentIdToken).mockResolvedValue('mock-jwt-token');
      vi.mocked(approveBookingRequestApi).mockRejectedValueOnce(
        new ApiError(409, 'Conflict', undefined, undefined, 'Approval conflict')
      );

      const pendingBooking = makeBooking({
        id: 'req-pending-1',
        deskId: 'd-2',
        status: 'pending_approval',
      });

      const harness = createStatefulHarness({
        initialCurrentUser: adminUser,
        initialLocations: [londonLocation],
        initialBookings: [pendingBooking],
      });

      let ctx = harness.renderPass();
      ctx.approveBookingRequest('req-pending-1', 'Try approve');
      await new Promise(resolve => setTimeout(resolve, 0));

      ctx = harness.renderPass();
      expect(ctx.bookings[0].status).toBe('pending_approval');
      expect(ctx.apiError).toBe('Approval conflict');
    });

    it('cascades booking removal on deleteDesk and restores both desk and bookings if deleteDeskApi fails', async () => {
      vi.mocked(getCurrentIdToken).mockResolvedValue('mock-jwt-token');
      vi.mocked(deleteDeskApi).mockRejectedValueOnce(new Error('500 Delete failed'));

      const desk1 = makeDesk({ id: 'd-1', code: 'LDN-401' });
      const desk2 = makeDesk({ id: 'd-2', code: 'LDN-402' });
      const bookingOnDesk1 = makeBooking({ id: 'b-d1', deskId: 'd-1' });
      const bookingOnDesk2 = makeBooking({ id: 'b-d2', deskId: 'd-2' });

      const harness = createStatefulHarness({
        initialCurrentUser: adminUser,
        initialLocations: [londonLocation],
        initialDesks: [desk1, desk2],
        initialBookings: [bookingOnDesk1, bookingOnDesk2],
      });

      let ctx = harness.renderPass();
      ctx.deleteDesk('d-1');
      await new Promise(resolve => setTimeout(resolve, 0));
      ctx = harness.renderPass();
      expect(ctx.desks.map(d => d.id)).toEqual(['d-1', 'd-2']);
      expect(ctx.bookings.map(b => b.id)).toEqual(['b-d1', 'b-d2']);
      expect(ctx.apiError).toBe('500 Delete failed');

      vi.mocked(deleteDeskApi).mockResolvedValueOnce(undefined);
      ctx.deleteDesk('d-1');
      await new Promise(resolve => setTimeout(resolve, 0));
      ctx = harness.renderPass();
      expect(ctx.desks.map(d => d.id)).toEqual(['d-2']);
      expect(ctx.bookings.map(b => b.id)).toEqual(['b-d2']);
      expect(ctx.apiError).toBeNull();
    });
  });
});
