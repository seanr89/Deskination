import React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { UserProfileView } from '../UserProfileView';
import * as DeskBookingContext from '../../context/DeskBookingContext';
import * as AuthHook from '../../hooks/useAuth';
import type { Location, User, UserStats } from '../../types/deskBooking';

vi.mock('../../context/DeskBookingContext', () => {
  const useDeskBooking = vi.fn();
  return {
    useDeskBooking,
    useWorkspaceSelection: useDeskBooking,
    useWorkspaceDataContext: useDeskBooking,
    useWorkspaceAnalyticsContext: useDeskBooking,
    useWorkspaceActions: useDeskBooking,
  };
});

vi.mock('../../hooks/useAuth', () => ({
  useAuth: vi.fn(),
}));

const employeeUser: User = {
  id: 'usr-emp-1',
  name: 'Alex Morgan',
  email: 'alex.morgan@deskination.io',
  role: 'employee',
  department: 'Engineering',
  jobTitle: 'Senior Software Engineer',
  avatarColor: 'bg-indigo-600',
};

const managerUser: User = {
  id: 'usr-mgr-1',
  name: 'Priya Patel',
  email: 'priya.patel@deskination.io',
  role: 'manager',
  department: 'Core Infrastructure',
  jobTitle: 'Engineering Manager',
  avatarColor: 'bg-teal-600',
};

const adminUser: User = {
  id: 'usr-admin-1',
  name: 'Elena Rostova',
  email: 'elena.rostova@deskination.io',
  role: 'admin',
  department: 'Workplace Operations',
  jobTitle: 'Director of Workplace & Facilities',
  avatarColor: 'bg-blue-700',
};

const ownerUser: User = {
  id: 'usr-owner-sean',
  name: 'Sean Rafferty',
  email: 'srafferty89@gmail.com',
  role: 'owner',
  department: 'Platform & Executive Leadership',
  jobTitle: 'Platform Owner',
  avatarColor: 'bg-slate-900',
};

const mockLocation: Location = {
  id: 'loc-belfast',
  name: 'Belfast Hub (Titanic Quarter)',
  city: 'Belfast',
  country: 'United Kingdom',
  address: '1 Olympic Way',
  timezone: 'Europe/London',
  advanceBookingDaysLimit: 21,
  openingHours: '08:00 - 19:30',
  description: 'Waterside engineering workspace',
  floors: [],
};

const mockStats: UserStats = {
  totalBookings: 12,
  upcomingCount: 2,
  completedCount: 9,
  cancelledCount: 1,
  pendingApprovalsCount: 0,
  cancellationRate: 8,
  mostCommonDesk: {
    deskCode: 'BFS-201',
    deskName: 'Desk 201',
    count: 5,
  },
  preferredSlot: 'full_day',
  daysInOfficeThisMonth: 4,
};

function createDeskContextMock(
  overrides: Partial<ReturnType<typeof DeskBookingContext.useDeskBooking>> = {}
) {
  return {
    users: [employeeUser, adminUser],
    currentUser: employeeUser,
    setCurrentUser: vi.fn(),
    upsertUser: vi.fn(),
    locations: [mockLocation],
    currentLocationId: mockLocation.id,
    setCurrentLocationId: vi.fn(),
    currentFloorId: '',
    setCurrentFloorId: vi.fn(),
    desks: [],
    bookings: [],
    selectedDate: '2026-11-13',
    setSelectedDate: vi.fn(),
    selectedSlot: 'full_day' as const,
    setSelectedSlot: vi.fn(),
    bookDesk: vi.fn(),
    requestDeskBooking: vi.fn(),
    cancelBooking: vi.fn(),
    checkInBooking: vi.fn(),
    approveBookingRequest: vi.fn(),
    rejectBookingRequest: vi.fn(),
    updateDeskAllocation: vi.fn(),
    addLocation: vi.fn(),
    updateLocation: vi.fn(),
    deleteLocation: vi.fn(),
    addDesk: vi.fn(),
    updateDesk: vi.fn(),
    deleteDesk: vi.fn(),
    updateDeskPosition: vi.fn(),
    batchUpdateDeskPositions: vi.fn(),
    updateFloorElements: vi.fn(),
    saveFloorLayout: vi.fn(async () => true),
    getUserStats: vi.fn(() => mockStats),
    getDeskAvailability: vi.fn(() => ({
      morning: true,
      afternoon: true,
      full_day: true,
    })),
    getLocationOccupancy: vi.fn(() => ({ total: 0, booked: 0, rate: 0 })),
    getColleaguesInOfficeToday: vi.fn(() => []),
    ensureUsersLoaded: vi.fn(async () => {}),
    ensureFloorLoaded: vi.fn(async () => {}),
    ensureUserStats: vi.fn(),
    ensureDateAvailability: vi.fn(),
    ensureColleagues: vi.fn(),
    isHydrating: false,
    bookingsTotalCount: 0,
    bookingsHasMore: false,
    isLoadingMoreBookings: false,
    loadMoreBookings: vi.fn(async () => {}),
    apiError: null,
    clearApiError: vi.fn(),
    refreshWorkspace: vi.fn(async () => {}),
    resetToDefaults: vi.fn(),
    ...overrides,
  };
}

function createAuthMock(
  overrides: Partial<ReturnType<typeof AuthHook.useAuth>> = {}
) {
  return {
    firebaseUser: null,
    workspaceUser: employeeUser,
    idToken: null,
    tokenResult: null,
    isLoading: false,
    isAuthenticated: true,
    isFirebaseConfigured: true,
    authMode: 'firebase' as const,
    error: null,
    signIn: vi.fn(),
    signUp: vi.fn(),
    signOut: vi.fn(async () => {}),
    sendPasswordReset: vi.fn(),
    updatePassword: vi.fn(),
    refreshIdToken: vi.fn(async () => null),
    saveRuntimeConfig: vi.fn(() => true),
    clearRuntimeConfig: vi.fn(),
    clearError: vi.fn(),
    ...overrides,
  };
}

describe('UserProfileView', () => {
  const mockedUseDeskBooking = vi.mocked(DeskBookingContext.useDeskBooking);
  const mockedUseAuth = vi.mocked(AuthHook.useAuth);

  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('renders staff profile details, preferred hub, and staff role access', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: employeeUser })
    );
    mockedUseAuth.mockReturnValue(
      createAuthMock({ workspaceUser: employeeUser })
    );

    const html = renderToStaticMarkup(<UserProfileView />);

    expect(html).toContain('Alex Morgan');
    expect(html).toContain('alex.morgan@deskination.io');
    expect(html).toContain('Engineering');
    expect(html).toContain('Senior Software Engineer');
    expect(html).toContain('Workspace Staff');
    expect(html).toContain('Belfast Hub (Titanic Quarter) (Belfast)');
    expect(html).toContain('BFS-201');
    expect(html).toContain('Manager role required');
    expect(html).toContain('Admin role required');
    expect(html).toContain('<details ');
    expect(html).not.toMatch(/<details[^>]*\sopen(=|\s|>)/);
    expect(html).toContain('Session details');
  });

  it('renders Team Manager badge and team permission enabled when role is manager', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: managerUser })
    );
    mockedUseAuth.mockReturnValue(
      createAuthMock({ workspaceUser: managerUser })
    );

    const html = renderToStaticMarkup(<UserProfileView />);

    expect(html).toContain('Priya Patel');
    expect(html).toContain('Team Manager');
    expect(html).toContain('View My Team roster &amp; direct-report schedules');
    expect(html).not.toContain('Manager role required');
    expect(html).toContain('Admin role required');
  });

  it('renders admin role badge and active admin permissions when role is admin', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: adminUser })
    );
    mockedUseAuth.mockReturnValue(
      createAuthMock({ workspaceUser: adminUser })
    );

    const html = renderToStaticMarkup(<UserProfileView />);

    expect(html).toContain('Elena Rostova');
    expect(html).toContain('Office Operations Admin');
    expect(html).toContain('Approve or reject pending desk requests');
    expect(html).not.toContain('Admin role required');
  });

  it('renders Platform Owner badge and active full permissions when role is owner', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: ownerUser })
    );
    mockedUseAuth.mockReturnValue(
      createAuthMock({ workspaceUser: ownerUser })
    );

    const html = renderToStaticMarkup(<UserProfileView />);

    expect(html).toContain('Sean Rafferty');
    expect(html).toContain('srafferty89@gmail.com');
    expect(html).toContain('Platform Owner');
    expect(html).toContain('Approve or reject pending desk requests');
    expect(html).not.toContain('Admin role required');
  });

  it('renders disabled UK GDPR placeholder controls with a Not Yet Implemented advisory', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: employeeUser })
    );
    mockedUseAuth.mockReturnValue(
      createAuthMock({ workspaceUser: employeeUser })
    );

    const html = renderToStaticMarkup(<UserProfileView />);

    expect(html).toContain('Data Privacy &amp; UK GDPR Controls');
    expect(html).toContain('Not Yet Implemented');
    expect(html).toContain('Request Data Access');
    expect(html).toContain('Export My Data');
    expect(html).toContain('Request Rectification');
    expect(html).toContain('Manage Processing');
    expect(html).toContain('Request Erasure');
    expect(html).toContain('disabled=""');
  });
});
