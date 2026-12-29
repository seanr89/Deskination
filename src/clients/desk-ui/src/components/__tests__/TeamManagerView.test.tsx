import React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { TeamManagerView } from '../TeamManagerView';
import * as DeskBookingContext from '../../context/DeskBookingContext';
import type { User } from '../../types/deskBooking';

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

const employeeUser: User = {
  id: 'usr-emp-1',
  name: 'Alex Morgan',
  email: 'alex.morgan@deskination.io',
  role: 'employee',
  department: 'Engineering',
  jobTitle: 'Software Engineer',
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

function createDeskContextMock(currentUser: User) {
  return {
    users: [currentUser],
    currentUser,
    setCurrentUser: vi.fn(),
    upsertUser: vi.fn(),
    locations: [],
    currentLocationId: '',
    setCurrentLocationId: vi.fn(),
    currentFloorId: '',
    setCurrentFloorId: vi.fn(),
    desks: [],
    bookings: [],
    selectedDate: '2026-10-25',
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
    getUserStats: vi.fn(),
    getDeskAvailability: vi.fn(),
    getLocationOccupancy: vi.fn(),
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
  };
}

describe('TeamManagerView', () => {
  const mockedUseDeskBooking = vi.mocked(DeskBookingContext.useDeskBooking);

  beforeEach(() => {
    vi.clearAllMocks();
  });

  it('denies access to staff users without manager/admin role', () => {
    mockedUseDeskBooking.mockReturnValue(createDeskContextMock(employeeUser));
    const html = renderToStaticMarkup(<TeamManagerView />);
    expect(html).toContain('Manager Access Required');
  });

  it('renders read-only My Team view for managers with roster and schedule tabs', () => {
    mockedUseDeskBooking.mockReturnValue(createDeskContextMock(managerUser));
    const html = renderToStaticMarkup(<TeamManagerView />);
    expect(html).toContain('My Team &amp; Attendance');
    expect(html).toContain('Manager View · Read-Only');
    expect(html).toContain('Team Roster');
    expect(html).toContain('7-Day Schedule');
  });
});
