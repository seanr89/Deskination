import type React from 'react';
import type {
  Booking,
  ColleaguePresence,
  Desk,
  DeskAllocationType,
  FloorElement,
  Location,
  SlotAvailability,
  SlotType,
  User,
  UserDirectoryItem,
  UserStats,
} from '../types/deskBooking';

export interface BookingActionResult {
  success: boolean;
  message: string;
  booking?: Booking;
}

export interface LocationOccupancy {
  total: number;
  booked: number;
  rate: number;
}

export interface SaveFloorLayoutParams {
  locationId: string;
  floorId: string;
  positionUpdates: { id: string; position: { x: number; y: number }; rotation?: number }[];
  addedDesks: Desk[];
  updatedDesks: Desk[];
  deletedDeskIds: string[];
  elements?: FloorElement[];
}

export interface WorkspaceSelectionContextType {
  currentLocationId: string;
  setCurrentLocationId: (id: string) => void;
  currentFloorId: string;
  setCurrentFloorId: (id: string) => void;
  selectedDate: string;
  setSelectedDate: (date: string) => void;
  selectedSlot: SlotType;
  setSelectedSlot: (slot: SlotType) => void;
}

export interface WorkspaceDataContextType {
  users: UserDirectoryItem[];
  currentUser: User;
  locations: Location[];
  desks: Desk[];
  bookings: Booking[];
  isHydrating: boolean;
  bookingsTotalCount: number;
  bookingsHasMore: boolean;
  isLoadingMoreBookings: boolean;
  apiError: string | null;
}

export interface WorkspaceAnalyticsContextType {
  getUserStats: (userId: string) => UserStats;
  getDeskAvailability: (deskId: string, date: string) => SlotAvailability;
  getLocationOccupancy: (locationId: string, date: string) => LocationOccupancy;
  getColleaguesInOfficeToday: (locationId: string, date: string) => ColleaguePresence[];
  ensureUserStats: (userId: string) => void;
  ensureDateAvailability: (locationId: string, date: string) => void;
  ensureColleagues: (locationId: string, date: string) => void;
}

export interface WorkspaceActionsContextType {
  setCurrentUser: (user: User) => void;
  upsertUser: (user: User, options?: { skipPersist?: boolean }) => void;
  ensureUsersLoaded: () => Promise<void>;
  ensureFloorLoaded: (locationId: string, floorId: string) => Promise<void>;

  // Actions
  bookDesk: (
    deskId: string,
    date: string,
    slot: SlotType,
    notes?: string
  ) => Promise<BookingActionResult>;
  requestDeskBooking: (
    deskId: string,
    date: string,
    slot: SlotType,
    justification: string
  ) => Promise<BookingActionResult>;
  cancelBooking: (bookingId: string, reason?: string) => boolean;
  checkInBooking: (bookingId: string) => boolean;

  // Admin Operations & Approvals
  approveBookingRequest: (bookingId: string, note?: string) => boolean;
  rejectBookingRequest: (bookingId: string, reason: string) => boolean;
  updateDeskAllocation: (
    deskId: string,
    allocationType: DeskAllocationType,
    designatedUserId?: string,
    designatedUserName?: string,
    designatedDepartment?: string,
    requiresApproval?: boolean
  ) => void;
  addLocation: (loc: Omit<Location, 'id'>) => Location;
  updateLocation: (loc: Location) => void;
  deleteLocation: (id: string) => void;
  addDesk: (desk: Omit<Desk, 'id'>) => Desk;
  updateDesk: (desk: Desk) => void;
  deleteDesk: (id: string) => void;
  updateDeskPosition: (
    deskId: string,
    position: { x: number; y: number },
    rotation?: number
  ) => void;
  batchUpdateDeskPositions: (
    updates: { id: string; position: { x: number; y: number }; rotation?: number }[]
  ) => void;
  updateFloorElements: (
    locationId: string,
    floorId: string,
    elements: FloorElement[]
  ) => void;
  saveFloorLayout: (params: SaveFloorLayoutParams) => Promise<boolean>;

  // Hydration & API status
  loadMoreBookings: () => Promise<void>;
  clearApiError: () => void;
  refreshWorkspace: () => Promise<void>;

  // Reset
  resetToDefaults: () => void;
}

export interface DeskBookingContextType
  extends WorkspaceSelectionContextType,
    WorkspaceDataContextType,
    WorkspaceAnalyticsContextType,
    WorkspaceActionsContextType {}

export interface DeskBookingProviderProps {
  children: React.ReactNode;
  initialUsers?: UserDirectoryItem[];
  initialCurrentUser?: User;
  initialLocations?: Location[];
  initialDesks?: Desk[];
  initialBookings?: Booking[];
}

export const EMPTY_USER: User = {
  id: '',
  name: 'Workspace Member',
  email: '',
  role: 'employee',
  department: 'General Operations',
  jobTitle: 'Team Member',
  avatarColor: 'bg-slate-600',
};

export const DEFAULT_USER_STATS: UserStats = {
  totalBookings: 0,
  upcomingCount: 0,
  completedCount: 0,
  cancelledCount: 0,
  pendingApprovalsCount: 0,
  cancellationRate: 0,
  mostCommonDesk: null,
  preferredSlot: 'balanced',
  daysInOfficeThisMonth: 0,
};

export const DEFAULT_SLOT_AVAILABILITY: SlotAvailability = {
  morning: true,
  afternoon: true,
  full_day: true,
  isDesignatedToOther: false,
  requiresApproval: false,
  bookedBy: {},
};
