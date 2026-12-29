import { getCurrentIdToken } from './authService';
import { normalizeServerSearchTerm } from '../utils/searchUtils';
import type {
  Booking,
  BookingListItem,
  BookingStatus,
  ColleaguePresence,
  DailyOccupancyReportResponse,
  Desk,
  DeskAllocationType,
  DeskPosition,
  DeskType,
  Floor,
  FloorElement,
  Location,
  Role,
  SlotAvailability,
  SlotType,
  TeamAttendanceStatus,
  TeamBookingItem,
  TeamMemberSummary,
  User,
  UserDirectoryItem,
  UserStats,
} from '../types/deskBooking';

export const DEFAULT_API_TIMEOUT_MS = 30_000;

export interface ApiRequestOptions extends Omit<RequestInit, 'headers'> {
  headers?: Record<string, string>;
  requireAuth?: boolean;
  forceTokenRefresh?: boolean;
  /** Optional request timeout in milliseconds. Defaults to DEFAULT_API_TIMEOUT_MS (30s). Set <= 0 to disable. */
  timeoutMs?: number;
}

export type ApiCallOptions = Pick<ApiRequestOptions, 'signal' | 'timeoutMs'>;

export function isAbortError(err: unknown): boolean {
  if (typeof DOMException !== 'undefined' && err instanceof DOMException) {
    return err.name === 'AbortError';
  }
  return err instanceof Error && err.name === 'AbortError';
}

export interface BookingActionApiResponse {
  success: boolean;
  message: string;
  booking?: Booking;
}

export interface WorkspaceSnapshotApiResponse {
  users: User[];
  locations: Location[];
  desks: Desk[];
  bookings: Booking[];
}

export interface WorkspaceAnalyticsApiResponse {
  availabilityByDate: Record<string, Record<string, SlotAvailability>>;
  occupancyByDate: Record<string, { total: number; booked: number; rate: number }>;
  colleaguesByDate: Record<string, ColleaguePresence[]>;
  userStats?: UserStats | null;
}

export interface PaginatedResponse<T> {
  items: T[];
  totalCount: number;
  hasMore: boolean;
  nextCursor: string | null;
}

export class ApiError extends Error {
  readonly status: number;
  readonly statusText: string;
  readonly body?: unknown;
  readonly serverMessage?: string;

  constructor(
    status: number,
    statusText: string,
    rawBody?: string,
    parsedBody?: unknown,
    serverMessage?: string
  ) {
    super(`API Error (${status} ${statusText})${rawBody ? `: ${rawBody}` : ''}`);
    this.name = 'ApiError';
    this.status = status;
    this.statusText = statusText;
    this.body = parsedBody;
    this.serverMessage = serverMessage;
  }
}

const DEFAULT_API_BASE_URL =
  import.meta.env.VITE_API_BASE_URL?.trim() ||
  import.meta.env.VITE_BOOKING_API_URL?.trim() ||
  'http://localhost:8080';

function withNormalizedSearch<T extends { search?: string }>(params?: T): T | undefined {
  if (!params) return undefined;
  return {
    ...params,
    search: normalizeServerSearchTerm(params.search),
  };
}

function buildQueryString(params?: Record<string, string | number | boolean | undefined>): string {
  if (!params) return '';
  const searchParams = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== '') {
      searchParams.set(key, String(value));
    }
  }
  const qs = searchParams.toString();
  return qs ? `?${qs}` : '';
}

/**
 * Builds standard HTTP headers including the Firebase Authentication Bearer JWT
 * when a user is signed in.
 */
export async function buildAuthHeaders(
  customHeaders: Record<string, string> = {},
  forceTokenRefresh = false
): Promise<Record<string, string>> {
  const headers: Record<string, string> = {
    'Content-Type': 'application/json',
    ...customHeaders,
  };

  const token = await getCurrentIdToken(forceTokenRefresh);
  if (token) {
    headers.Authorization = `Bearer ${token}`;
  }

  return headers;
}

function createRequestSignal(
  callerSignal?: AbortSignal | null,
  timeoutMs: number = DEFAULT_API_TIMEOUT_MS
): { signal?: AbortSignal; cleanup: () => void } {
  const hasTimeout = Number.isFinite(timeoutMs) && timeoutMs > 0;
  if (!callerSignal && !hasTimeout) {
    return { signal: undefined, cleanup: () => {} };
  }

  const controller = new AbortController();
  let timeoutId: ReturnType<typeof setTimeout> | undefined;

  const onCallerAbort = () => {
    controller.abort(callerSignal?.reason);
  };

  if (callerSignal) {
    if (callerSignal.aborted) {
      controller.abort(callerSignal.reason);
      return { signal: controller.signal, cleanup: () => {} };
    }
    callerSignal.addEventListener('abort', onCallerAbort, { once: true });
  }

  if (hasTimeout) {
    timeoutId = setTimeout(() => {
      const timeoutError =
        typeof DOMException !== 'undefined'
          ? new DOMException(`Request timed out after ${timeoutMs}ms`, 'TimeoutError')
          : Object.assign(new Error(`Request timed out after ${timeoutMs}ms`), { name: 'TimeoutError' });
      controller.abort(timeoutError);
    }, timeoutMs);
  }

  const cleanup = () => {
    if (timeoutId !== undefined) {
      clearTimeout(timeoutId);
      timeoutId = undefined;
    }
    if (callerSignal) {
      callerSignal.removeEventListener('abort', onCallerAbort);
    }
  };

  return { signal: controller.signal, cleanup };
}

async function executeApiFetch(
  endpoint: string,
  options: ApiRequestOptions = {}
): Promise<Response> {
  const {
    headers: customHeaders = {},
    requireAuth = false,
    forceTokenRefresh = false,
    timeoutMs = DEFAULT_API_TIMEOUT_MS,
    signal: callerSignal,
    ...fetchOptions
  } = options;

  const headers = await buildAuthHeaders(customHeaders, forceTokenRefresh);

  if (requireAuth && !headers.Authorization) {
    throw new Error('Authentication required: No active Firebase ID token available.');
  }

  const url = endpoint.startsWith('http')
    ? endpoint
    : `${DEFAULT_API_BASE_URL.replace(/\/$/, '')}/${endpoint.replace(/^\//, '')}`;

  const { signal, cleanup } = createRequestSignal(callerSignal, timeoutMs);

  try {
    const response = await fetch(url, {
      ...fetchOptions,
      headers,
      signal,
    });

    if (!response.ok) {
      const errorBody = await response.text().catch(() => '');
      let parsedBody: unknown = errorBody || undefined;
      let serverMessage: string | undefined;

      if (errorBody) {
        try {
          const json = JSON.parse(errorBody) as { message?: unknown };
          parsedBody = json;
          if (typeof json.message === 'string' && json.message.trim()) {
            serverMessage = json.message;
          }
        } catch {
          serverMessage = errorBody;
        }
      }

      throw new ApiError(
        response.status,
        response.statusText,
        errorBody || undefined,
        parsedBody,
        serverMessage
      );
    }

    return response;
  } finally {
    cleanup();
  }
}

/**
 * Executes an HTTP request against the Deskination booking-api service,
 * automatically injecting the Firebase Auth ID token in the Authorization header.
 */
export async function apiRequest<T>(
  endpoint: string,
  options: ApiRequestOptions = {}
): Promise<T> {
  const response = await executeApiFetch(endpoint, options);

  if (response.status === 204) {
    return undefined as T;
  }

  return (await response.json()) as T;
}

async function apiRequestWithMeta<T>(
  endpoint: string,
  options: ApiRequestOptions = {}
): Promise<PaginatedResponse<T>> {
  const response = await executeApiFetch(endpoint, options);
  const items = (await response.json()) as T[];
  const headers = response.headers;

  const rawTotal = headers?.get('X-Total-Count');
  const parsedTotal = rawTotal !== null && rawTotal !== undefined ? Number.parseInt(rawTotal, 10) : NaN;
  const totalCount = Number.isFinite(parsedTotal) && parsedTotal >= 0 ? parsedTotal : items.length;

  const rawHasMore = headers?.get('X-Has-More');
  const hasMore = rawHasMore?.trim().toLowerCase() === 'true';

  const rawCursor = headers?.get('X-Next-Cursor');
  const nextCursor = rawCursor && rawCursor.trim().length > 0 ? rawCursor.trim() : null;

  return {
    items,
    totalCount,
    hasMore,
    nextCursor,
  };
}

// --- Users Endpoints (/api/users) ---

export interface FetchUsersParams {
  search?: string;
  department?: string;
  role?: Role;
  managerId?: string;
  limit?: number;
  offset?: number;
}

export function fetchUsers(params?: FetchUsersParams, options?: ApiCallOptions): Promise<UserDirectoryItem[]> {
  return apiRequest<UserDirectoryItem[]>(
    `/api/users${buildQueryString(withNormalizedSearch(params) as Record<string, string | number | boolean | undefined>)}`,
    options
  );
}

export function fetchUsersPage(params?: FetchUsersParams, options?: ApiCallOptions): Promise<PaginatedResponse<UserDirectoryItem>> {
  return apiRequestWithMeta<UserDirectoryItem>(
    `/api/users${buildQueryString(withNormalizedSearch(params) as Record<string, string | number | boolean | undefined>)}`,
    options
  );
}

export function fetchCurrentUser(): Promise<User> {
  return apiRequest<User>('/api/users/me');
}

export function upsertCurrentUser(payload: {
  id?: string;
  name: string;
  email: string;
  department?: string;
  jobTitle?: string;
  avatarColor?: string;
  role?: Role;
}): Promise<User> {
  return apiRequest<User>('/api/users/me', {
    method: 'PUT',
    body: JSON.stringify(payload),
  });
}

export function createUserApi(payload: {
  id?: string;
  name: string;
  email: string;
  role?: Role;
  department?: string;
  jobTitle?: string;
  avatarColor?: string;
  managerId?: string;
}): Promise<User> {
  return apiRequest<User>('/api/users', {
    method: 'POST',
    body: JSON.stringify(payload),
  });
}

export function updateUserManagerApi(userId: string, managerId: string | null): Promise<User> {
  return apiRequest<User>(`/api/users/${encodeURIComponent(userId)}/manager`, {
    method: 'PATCH',
    body: JSON.stringify({ managerId }),
  });
}

// --- Manager Endpoints (/api/manager) ---

export interface FetchManagerTeamParams {
  date?: string;
  search?: string;
  locationId?: string;
  status?: TeamAttendanceStatus;
  managerId?: string;
  limit?: number;
  offset?: number;
}

export function fetchManagerTeam(
  params?: FetchManagerTeamParams,
  options?: ApiCallOptions
): Promise<TeamMemberSummary[]> {
  return apiRequest<TeamMemberSummary[]>(
    `/api/manager/team${buildQueryString(withNormalizedSearch(params) as Record<string, string | number | boolean | undefined>)}`,
    options
  );
}

export function fetchManagerTeamPage(
  params?: FetchManagerTeamParams,
  options?: ApiCallOptions
): Promise<PaginatedResponse<TeamMemberSummary>> {
  return apiRequestWithMeta<TeamMemberSummary>(
    `/api/manager/team${buildQueryString(withNormalizedSearch(params) as Record<string, string | number | boolean | undefined>)}`,
    options
  );
}

export interface FetchManagerTeamBookingsParams {
  from?: string;
  to?: string;
  locationId?: string;
  userId?: string;
  managerId?: string;
  limit?: number;
  offset?: number;
}

export function fetchManagerTeamBookings(
  params?: FetchManagerTeamBookingsParams,
  options?: ApiCallOptions
): Promise<TeamBookingItem[]> {
  return apiRequest<TeamBookingItem[]>(
    `/api/manager/team/bookings${buildQueryString(params as Record<string, string | number | boolean | undefined>)}`,
    options
  );
}

export function fetchManagerTeamBookingsPage(
  params?: FetchManagerTeamBookingsParams,
  options?: ApiCallOptions
): Promise<PaginatedResponse<TeamBookingItem>> {
  return apiRequestWithMeta<TeamBookingItem>(
    `/api/manager/team/bookings${buildQueryString(params as Record<string, string | number | boolean | undefined>)}`,
    options
  );
}

export function fetchUserById(id: string): Promise<User> {
  return apiRequest<User>(`/api/users/${encodeURIComponent(id)}`);
}

export function fetchUserStats(
  id: string,
  params?: { referenceDate?: string; month?: string },
  options?: ApiCallOptions
): Promise<UserStats> {
  return apiRequest<UserStats>(
    `/api/users/${encodeURIComponent(id)}/stats${buildQueryString(params)}`,
    options
  );
}

// --- Locations Endpoints (/api/locations) ---

export function fetchLocations(
  options?: ApiCallOptions & { includeElements?: boolean }
): Promise<Location[]> {
  const { includeElements, ...callOptions } = options ?? {};
  const hasCallOptions =
    callOptions.signal !== undefined || callOptions.timeoutMs !== undefined;
  const endpoint = `/api/locations${buildQueryString({ includeElements })}`;
  return hasCallOptions
    ? apiRequest<Location[]>(endpoint, callOptions)
    : apiRequest<Location[]>(endpoint);
}

export function fetchLocationFloor(
  locationId: string,
  floorId: string,
  options?: ApiCallOptions
): Promise<Floor> {
  return apiRequest<Floor>(
    `/api/locations/${encodeURIComponent(locationId)}/floors/${encodeURIComponent(floorId)}`,
    options
  );
}

export function fetchLocationById(id: string): Promise<Location> {
  return apiRequest<Location>(`/api/locations/${encodeURIComponent(id)}`);
}

export function createLocationApi(
  payload: Omit<Location, 'id'> & { id?: string }
): Promise<Location> {
  return apiRequest<Location>('/api/locations', {
    method: 'POST',
    body: JSON.stringify(payload),
  });
}

export function updateLocationApi(location: Location): Promise<Location> {
  return apiRequest<Location>(`/api/locations/${encodeURIComponent(location.id)}`, {
    method: 'PUT',
    body: JSON.stringify(location),
  });
}

export function deleteLocationApi(id: string): Promise<void> {
  return apiRequest<void>(`/api/locations/${encodeURIComponent(id)}`, {
    method: 'DELETE',
  });
}

export function updateFloorElementsApi(
  locationId: string,
  floorId: string,
  elements: FloorElement[]
): Promise<Floor> {
  return apiRequest<Floor>(
    `/api/locations/${encodeURIComponent(locationId)}/floors/${encodeURIComponent(floorId)}/elements`,
    {
      method: 'PUT',
      body: JSON.stringify({ elements }),
    }
  );
}

export function fetchLocationOccupancy(
  locationId: string,
  date: string,
  options?: ApiCallOptions
): Promise<{ total: number; booked: number; rate: number }> {
  return apiRequest<{ total: number; booked: number; rate: number }>(
    `/api/locations/${encodeURIComponent(locationId)}/occupancy${buildQueryString({ date })}`,
    options
  );
}

export function fetchLocationOccupancyRange(
  locationId: string,
  startDate: string,
  endDate: string,
  options?: ApiCallOptions
): Promise<Record<string, { total: number; booked: number; rate: number }>> {
  return apiRequest<Record<string, { total: number; booked: number; rate: number }>>(
    `/api/locations/${encodeURIComponent(locationId)}/occupancy/range${buildQueryString({
      startDate,
      endDate,
    })}`,
    options
  );
}

export function fetchDailyOccupancyReport(
  params: {
    startDate: string;
    endDate: string;
    locationId?: string;
  },
  options?: ApiCallOptions
): Promise<DailyOccupancyReportResponse> {
  return apiRequest<DailyOccupancyReportResponse>(
    `/api/locations/occupancy/report${buildQueryString(params)}`,
    options
  );
}

export function fetchLocationColleagues(
  locationId: string,
  date: string,
  options?: ApiCallOptions
): Promise<ColleaguePresence[]> {
  return apiRequest<ColleaguePresence[]>(
    `/api/locations/${encodeURIComponent(locationId)}/colleagues${buildQueryString({ date })}`,
    options
  );
}

// --- Desks Endpoints (/api/desks) ---

export interface FetchDesksParams {
  locationId?: string;
  floorId?: string;
  zoneId?: string;
  deskType?: DeskType;
  allocationType?: DeskAllocationType;
  status?: 'active' | 'maintenance';
  search?: string;
  limit?: number;
  offset?: number;
}

export function fetchDesks(params?: FetchDesksParams, options?: ApiCallOptions): Promise<Desk[]> {
  return apiRequest<Desk[]>(
    `/api/desks${buildQueryString(withNormalizedSearch(params) as Record<string, string | number | undefined>)}`,
    options
  );
}

export function fetchDesksPage(params?: FetchDesksParams, options?: ApiCallOptions): Promise<PaginatedResponse<Desk>> {
  return apiRequestWithMeta<Desk>(
    `/api/desks${buildQueryString(withNormalizedSearch(params) as Record<string, string | number | undefined>)}`,
    options
  );
}

export function fetchDeskById(id: string): Promise<Desk> {
  return apiRequest<Desk>(`/api/desks/${encodeURIComponent(id)}`);
}

export function fetchDeskAvailability(
  deskId: string,
  date: string
): Promise<SlotAvailability> {
  return apiRequest<SlotAvailability>(
    `/api/desks/${encodeURIComponent(deskId)}/availability${buildQueryString({ date })}`
  );
}

export function fetchDesksAvailability(
  params?: {
    date?: string;
    locationId?: string;
    floorId?: string;
  },
  options?: ApiCallOptions
): Promise<Record<string, SlotAvailability>> {
  return apiRequest<Record<string, SlotAvailability>>(
    `/api/desks/availability${buildQueryString(params)}`,
    options
  );
}

export function createDeskApi(
  payload: Omit<Desk, 'id'> & { id?: string }
): Promise<Desk> {
  return apiRequest<Desk>('/api/desks', {
    method: 'POST',
    body: JSON.stringify(payload),
  });
}

export function updateDeskApi(desk: Desk): Promise<Desk> {
  return apiRequest<Desk>(`/api/desks/${encodeURIComponent(desk.id)}`, {
    method: 'PUT',
    body: JSON.stringify(desk),
  });
}

export function updateDeskAllocationApi(
  deskId: string,
  payload: {
    allocationType: DeskAllocationType;
    designatedUserId?: string;
    designatedUserName?: string;
    designatedDepartment?: string;
    requiresApproval?: boolean;
  }
): Promise<Desk> {
  return apiRequest<Desk>(`/api/desks/${encodeURIComponent(deskId)}/allocation`, {
    method: 'PATCH',
    body: JSON.stringify(payload),
  });
}

export function updateDeskPositionApi(
  deskId: string,
  position: DeskPosition,
  rotation?: number
): Promise<Desk> {
  return apiRequest<Desk>(`/api/desks/${encodeURIComponent(deskId)}/position`, {
    method: 'PATCH',
    body: JSON.stringify({ position, rotation }),
  });
}

export function batchUpdateDeskPositionsApi(
  updates: { id: string; position: DeskPosition; rotation?: number }[]
): Promise<Desk[]> {
  return apiRequest<Desk[]>('/api/desks/positions', {
    method: 'PATCH',
    body: JSON.stringify({ updates }),
  });
}

export function deleteDeskApi(id: string): Promise<void> {
  return apiRequest<void>(`/api/desks/${encodeURIComponent(id)}`, {
    method: 'DELETE',
  });
}

// --- Bookings Endpoints (/api/bookings) ---

export interface FetchBookingsParams {
  locationId?: string;
  floorId?: string;
  deskId?: string;
  userId?: string;
  date?: string;
  startDate?: string;
  endDate?: string;
  status?: BookingStatus;
  slot?: SlotType;
  search?: string;
  limit?: number;
  offset?: number;
  cursor?: string;
  includeDetails?: boolean;
}

export function fetchBookings(params?: FetchBookingsParams, options?: ApiCallOptions): Promise<Booking[]> {
  return apiRequest<Booking[]>(
    `/api/bookings${buildQueryString(withNormalizedSearch(params) as Record<string, string | number | boolean | undefined>)}`,
    options
  );
}

export function fetchBookingsPage(params?: FetchBookingsParams, options?: ApiCallOptions): Promise<PaginatedResponse<Booking>> {
  return apiRequestWithMeta<Booking>(
    `/api/bookings${buildQueryString(withNormalizedSearch(params) as Record<string, string | number | boolean | undefined>)}`,
    options
  );
}

export function fetchBookingsListPage(
  params?: Omit<FetchBookingsParams, 'includeDetails'>,
  options?: ApiCallOptions
): Promise<PaginatedResponse<BookingListItem>> {
  return apiRequestWithMeta<BookingListItem>(
    `/api/bookings${buildQueryString(
      withNormalizedSearch({ ...params, includeDetails: false }) as Record<
        string,
        string | number | boolean | undefined
      >
    )}`,
    options
  );
}

const MAX_EXPORT_BOOKING_PAGES = 100;
const EXPORT_BOOKINGS_PAGE_SIZE = 500;

export async function fetchAllMatchingBookings(
  params?: Omit<FetchBookingsParams, 'limit' | 'offset' | 'cursor'>,
  options?: ApiCallOptions
): Promise<Booking[]> {
  const results: Booking[] = [];
  const seenIds = new Set<string>();
  let cursor: string | undefined;

  for (let page = 0; page < MAX_EXPORT_BOOKING_PAGES; page++) {
    if (options?.signal?.aborted) {
      break;
    }

    const response = await fetchBookingsPage(
      {
        ...params,
        limit: EXPORT_BOOKINGS_PAGE_SIZE,
        cursor,
      },
      options
    );

    for (const item of response.items) {
      if (!seenIds.has(item.id)) {
        seenIds.add(item.id);
        results.push(item);
      }
    }

    if (!response.hasMore || !response.nextCursor) {
      break;
    }

    cursor = response.nextCursor;
  }

  return results;
}

export function fetchBookingById(id: string): Promise<Booking> {
  return apiRequest<Booking>(`/api/bookings/${encodeURIComponent(id)}`);
}

export function createBookingApi(payload: {
  deskId: string;
  date: string;
  slot: SlotType;
  notes?: string;
  approvalReason?: string;
  isApprovalRequest?: boolean;
}): Promise<BookingActionApiResponse> {
  return apiRequest<BookingActionApiResponse>('/api/bookings', {
    method: 'POST',
    body: JSON.stringify(payload),
  });
}

export function updateBookingApi(
  id: string,
  payload: { slot?: SlotType; notes?: string }
): Promise<Booking> {
  return apiRequest<Booking>(`/api/bookings/${encodeURIComponent(id)}`, {
    method: 'PUT',
    body: JSON.stringify(payload),
  });
}

export function cancelBookingApi(id: string, reason?: string): Promise<Booking> {
  return apiRequest<Booking>(`/api/bookings/${encodeURIComponent(id)}/cancel`, {
    method: 'POST',
    body: JSON.stringify({ reason }),
  });
}

export function checkInBookingApi(id: string): Promise<Booking> {
  return apiRequest<Booking>(`/api/bookings/${encodeURIComponent(id)}/check-in`, {
    method: 'POST',
  });
}

export function approveBookingRequestApi(
  id: string,
  note?: string
): Promise<Booking> {
  return apiRequest<Booking>(`/api/bookings/${encodeURIComponent(id)}/approve`, {
    method: 'POST',
    body: JSON.stringify({ note }),
  });
}

export function rejectBookingRequestApi(
  id: string,
  reason: string
): Promise<Booking> {
  return apiRequest<Booking>(`/api/bookings/${encodeURIComponent(id)}/reject`, {
    method: 'POST',
    body: JSON.stringify({ reason }),
  });
}

// --- Workspace Endpoints (/api/workspace) ---

export function fetchWorkspaceAnalytics(
  params?: {
    locationId?: string;
    selectedDate?: string;
    todayDate?: string;
    advanceDays?: number;
    userId?: string;
    includeAvailability?: boolean;
    includeOccupancy?: boolean;
    includeColleagues?: boolean;
    includeUserStats?: boolean;
  },
  options?: ApiCallOptions
): Promise<WorkspaceAnalyticsApiResponse> {
  return apiRequest<WorkspaceAnalyticsApiResponse>(
    `/api/workspace/analytics${buildQueryString(params)}`,
    options
  );
}

export function resetWorkspaceApi(): Promise<WorkspaceSnapshotApiResponse> {
  return apiRequest<WorkspaceSnapshotApiResponse>('/api/workspace/reset', {
    method: 'POST',
  });
}

