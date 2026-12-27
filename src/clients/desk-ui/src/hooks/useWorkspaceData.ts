import { useState, useEffect, useCallback, useRef } from 'react';
import type { Booking, Desk, Location, SlotType, User, UserDirectoryItem } from '../types/deskBooking';
import { EMPTY_USER, type DeskBookingProviderProps } from '../context/deskBookingTypes';
import { formatIsoDate, getTodayIsoDate } from '../utils/dateUtils';
import { getCurrentIdToken, subscribeToAuthChanges } from '../services/authService';
import {
  ApiError,
  createUserApi,
  fetchBookingsPage,
  fetchDesksPage,
  fetchLocationFloor,
  fetchLocations,
  fetchUsersPage,
  isAbortError,
  upsertCurrentUser,
  type PaginatedResponse,
} from '../services/apiClient';

export const DEFAULT_BOOKINGS_LOOKBACK_DAYS = 90;
export const DEFAULT_BOOKINGS_HYDRATION_LIMIT = 500;
const COLLECTION_DRAIN_PAGE_SIZE = 500;
const MAX_COLLECTION_DRAIN_PAGES = 10;

async function drainOffsetPages<T>(
  fetchPage: (params: { limit: number; offset: number }) => Promise<PaginatedResponse<T>>,
  signal?: AbortSignal
): Promise<T[]> {
  const results: T[] = [];
  let offset = 0;

  for (let page = 0; page < MAX_COLLECTION_DRAIN_PAGES; page++) {
    if (signal?.aborted) {
      return results;
    }
    const response = await fetchPage({ limit: COLLECTION_DRAIN_PAGE_SIZE, offset });
    results.push(...response.items);
    if (!response.hasMore || response.items.length === 0) {
      break;
    }
    offset += response.items.length;
  }

  return results;
}

export function getBookingsLookbackIsoDate(
  todayIso: string,
  lookbackDays = DEFAULT_BOOKINGS_LOOKBACK_DAYS
): string {
  const baseDate = new Date(`${todayIso}T00:00:00`);
  baseDate.setDate(baseDate.getDate() - Math.max(0, lookbackDays));
  return formatIsoDate(baseDate);
}

export function extractApiErrorMessage(err: unknown, fallback: string): string {
  if (err instanceof ApiError) {
    return err.serverMessage || err.message;
  }
  if (err instanceof Error && err.message) {
    return err.message;
  }
  return fallback;
}

export function useWorkspaceData(props: Omit<DeskBookingProviderProps, 'children'>) {
  const {
    initialUsers = [],
    initialCurrentUser = EMPTY_USER,
    initialLocations = [],
    initialDesks = [],
    initialBookings = [],
  } = props;

  const [users, setUsers] = useState<UserDirectoryItem[]>(initialUsers);
  const [currentUser, setCurrentUser] = useState<User>(initialCurrentUser);
  const [locations, setLocations] = useState<Location[]>(initialLocations);
  const [currentLocationId, setCurrentLocationId] = useState<string>(
    () => initialLocations[0]?.id ?? ''
  );
  const [currentFloorId, setCurrentFloorId] = useState<string>(
    () => initialLocations[0]?.floors?.[0]?.id ?? ''
  );
  const [desks, setDesks] = useState<Desk[]>(initialDesks);
  const [bookings, setBookings] = useState<Booking[]>(initialBookings);
  const [bookingsTotalCount, setBookingsTotalCount] = useState<number>(initialBookings.length);
  const [bookingsHasMore, setBookingsHasMore] = useState<boolean>(false);
  const [bookingsNextCursor, setBookingsNextCursor] = useState<string | null>(null);
  const [bookingsHydrationStartDate, setBookingsHydrationStartDate] = useState<string | undefined>(undefined);
  const [isLoadingMoreBookings, setIsLoadingMoreBookings] = useState<boolean>(false);
  const [selectedDate, setSelectedDate] = useState<string>(() => getTodayIsoDate());
  const [selectedSlot, setSelectedSlot] = useState<SlotType>('full_day');
  const [isHydrating, setIsHydrating] = useState<boolean>(false);
  const [apiError, setApiError] = useState<string | null>(null);
  const [dataVersion, setDataVersion] = useState<number>(0);

  const inFlightHydrationRef = useRef<Promise<void> | null>(null);
  const hydrationAbortControllerRef = useRef<AbortController | null>(null);
  const inFlightUsersLoadRef = useRef<Promise<void> | null>(null);
  const usersLoadAbortRef = useRef<AbortController | null>(null);
  const usersLoadedRef = useRef<boolean>(false);
  const loadedFloorsRef = useRef<Set<string>>(new Set());
  const inFlightFloorLoadsRef = useRef<Map<string, Promise<void>>>(new Map());
  const floorLoadAbortsRef = useRef<Map<string, AbortController>>(new Map());
  const locationsRef = useRef<Location[]>(locations);
  locationsRef.current = locations;
  const lastHydratedUidRef = useRef<string | null>(null);
  const lastSyncedUserSignatureRef = useRef<string | null>(null);
  const currentUserRef = useRef<User>(currentUser);
  currentUserRef.current = currentUser;

  const bumpDataVersion = useCallback(() => {
    setDataVersion(v => v + 1);
  }, []);

  const clearApiError = useCallback(() => {
    setApiError(null);
  }, []);

  // Keep floor ID synchronized when location changes
  useEffect(() => {
    const loc = locations.find(l => l.id === currentLocationId);
    if (loc && loc.floors.length > 0) {
      const exists = loc.floors.some(f => f.id === currentFloorId);
      if (!exists) {
        setCurrentFloorId(loc.floors[0].id);
      }
    }
  }, [currentLocationId, locations, currentFloorId]);

  const runAuthenticatedApi = useCallback(
    async <T,>(action: () => Promise<T>, onError?: () => void): Promise<T | null> => {
      try {
        const token = await getCurrentIdToken();
        if (!token) return null;
        const result = await action();
        setApiError(null);
        return result;
      } catch (err) {
        setApiError(extractApiErrorMessage(err, 'Failed to communicate with booking-api.'));
        onError?.();
        return null;
      }
    },
    []
  );

  const hydrateFromBackend = useCallback(async () => {
    if (inFlightHydrationRef.current) {
      return inFlightHydrationRef.current;
    }

    const controller = new AbortController();
    hydrationAbortControllerRef.current = controller;
    const { signal } = controller;

    const task = (async () => {
      setIsHydrating(true);
      setApiError(null);
      try {
        const startDate = getBookingsLookbackIsoDate(getTodayIsoDate());
        setBookingsHydrationStartDate(startDate);
        const shouldRefreshUsers = usersLoadedRef.current;
        const [remoteLocations, remoteDesks, remoteBookingsPage, remoteUsers] = await Promise.all([
          fetchLocations({ includeElements: false, signal }),
          drainOffsetPages(params => fetchDesksPage(params, { signal }), signal),
          fetchBookingsPage(
            {
              startDate,
              limit: DEFAULT_BOOKINGS_HYDRATION_LIMIT,
            },
            { signal }
          ),
          shouldRefreshUsers
            ? drainOffsetPages(params => fetchUsersPage(params, { signal }), signal)
            : Promise.resolve<UserDirectoryItem[] | null>(null),
        ]);

        if (signal.aborted) {
          return;
        }

        for (const abortController of floorLoadAbortsRef.current.values()) {
          abortController.abort();
        }
        floorLoadAbortsRef.current.clear();
        inFlightFloorLoadsRef.current.clear();
        loadedFloorsRef.current.clear();

        if (remoteUsers !== null) {
          setUsers(remoteUsers);
        }
        setLocations(remoteLocations);
        setDesks(remoteDesks);
        setBookings(remoteBookingsPage.items);
        setBookingsTotalCount(remoteBookingsPage.totalCount);
        setBookingsHasMore(remoteBookingsPage.hasMore);
        setBookingsNextCursor(remoteBookingsPage.nextCursor);
        bumpDataVersion();

        if (remoteLocations.length > 0) {
          setCurrentLocationId(prevLocId => {
            const validLoc = remoteLocations.find(l => l.id === prevLocId);
            return validLoc ? validLoc.id : remoteLocations[0].id;
          });
          setCurrentFloorId(prevFloorId => {
            const validFloor = remoteLocations.some(l => l.floors.some(f => f.id === prevFloorId));
            return validFloor ? prevFloorId : remoteLocations[0].floors[0]?.id || '';
          });
        }
      } catch (err) {
        if (signal.aborted || isAbortError(err)) {
          lastHydratedUidRef.current = null;
          return;
        }
        lastHydratedUidRef.current = null;
        setApiError(
          extractApiErrorMessage(err, 'Unable to load workspace data from booking-api.')
        );
      } finally {
        if (hydrationAbortControllerRef.current === controller) {
          hydrationAbortControllerRef.current = null;
          setIsHydrating(false);
          inFlightHydrationRef.current = null;
        }
      }
    })();

    inFlightHydrationRef.current = task;
    return task;
  }, [bumpDataVersion]);

  const ensureUsersLoaded = useCallback(async () => {
    if (usersLoadedRef.current) {
      return;
    }
    if (inFlightUsersLoadRef.current) {
      return inFlightUsersLoadRef.current;
    }

    const controller = new AbortController();
    usersLoadAbortRef.current = controller;
    const { signal } = controller;

    const task = (async () => {
      try {
        const token = await getCurrentIdToken();
        if (!token || signal.aborted) {
          return;
        }

        const remoteUsers = await drainOffsetPages(
          params => fetchUsersPage(params, { signal }),
          signal
        );

        if (signal.aborted) {
          return;
        }

        setUsers(remoteUsers);
        usersLoadedRef.current = true;
      } catch (err) {
        if (signal.aborted || isAbortError(err)) {
          return;
        }
        setApiError(
          extractApiErrorMessage(err, 'Unable to load workspace users from booking-api.')
        );
      } finally {
        if (usersLoadAbortRef.current === controller) {
          usersLoadAbortRef.current = null;
          inFlightUsersLoadRef.current = null;
        }
      }
    })();

    inFlightUsersLoadRef.current = task;
    return task;
  }, []);

  const ensureFloorLoaded = useCallback(async (locationId: string, floorId: string) => {
    if (!locationId || !floorId) {
      return;
    }

    const floorKey = `${locationId}:${floorId}`;
    if (loadedFloorsRef.current.has(floorKey)) {
      return;
    }

    const existingLoc = locationsRef.current.find(l => l.id === locationId);
    const existingFloor = existingLoc?.floors.find(f => f.id === floorId);
    if (existingFloor && existingFloor.elements !== undefined) {
      loadedFloorsRef.current.add(floorKey);
      return;
    }

    const existingTask = inFlightFloorLoadsRef.current.get(floorKey);
    if (existingTask) {
      return existingTask;
    }

    const controller = new AbortController();
    floorLoadAbortsRef.current.set(floorKey, controller);
    const { signal } = controller;

    const task = (async () => {
      try {
        const token = await getCurrentIdToken();
        if (!token || signal.aborted) {
          return;
        }

        const loadedFloor = await fetchLocationFloor(locationId, floorId, { signal });
        if (signal.aborted) {
          return;
        }

        loadedFloorsRef.current.add(floorKey);
        setLocations(prev =>
          prev.map(loc =>
            loc.id === locationId
              ? {
                  ...loc,
                  floors: loc.floors.map(fl =>
                    fl.id === floorId ? loadedFloor : fl
                  ),
                }
              : loc
          )
        );
      } catch (err) {
        if (signal.aborted || isAbortError(err)) {
          return;
        }
        setApiError(
          extractApiErrorMessage(err, 'Unable to load floor layout from booking-api.')
        );
      } finally {
        if (floorLoadAbortsRef.current.get(floorKey) === controller) {
          floorLoadAbortsRef.current.delete(floorKey);
          inFlightFloorLoadsRef.current.delete(floorKey);
        }
      }
    })();

    inFlightFloorLoadsRef.current.set(floorKey, task);
    return task;
  }, []);

  const loadMoreBookings = useCallback(async () => {
    if (!bookingsHasMore || !bookingsNextCursor || isLoadingMoreBookings) {
      return;
    }

    setIsLoadingMoreBookings(true);
    try {
      const nextPage = await fetchBookingsPage({
        startDate: bookingsHydrationStartDate,
        limit: DEFAULT_BOOKINGS_HYDRATION_LIMIT,
        cursor: bookingsNextCursor,
      });

      setBookings(prev => {
        const seen = new Set(prev.map(b => b.id));
        const appended = nextPage.items.filter(b => !seen.has(b.id));
        return appended.length > 0 ? [...prev, ...appended] : prev;
      });
      setBookingsTotalCount(nextPage.totalCount);
      setBookingsHasMore(nextPage.hasMore);
      setBookingsNextCursor(nextPage.nextCursor);
      bumpDataVersion();
    } catch (err) {
      setApiError(
        extractApiErrorMessage(err, 'Unable to load additional bookings from booking-api.')
      );
    } finally {
      setIsLoadingMoreBookings(false);
    }
  }, [bookingsHasMore, bookingsNextCursor, bookingsHydrationStartDate, isLoadingMoreBookings, bumpDataVersion]);

  useEffect(() => {
    const unsubscribe = subscribeToAuthChanges(fbUser => {
      if (!fbUser) {
        hydrationAbortControllerRef.current?.abort();
        usersLoadAbortRef.current?.abort();
        for (const abortController of floorLoadAbortsRef.current.values()) {
          abortController.abort();
        }
        floorLoadAbortsRef.current.clear();
        inFlightFloorLoadsRef.current.clear();
        loadedFloorsRef.current.clear();
        lastHydratedUidRef.current = null;
        lastSyncedUserSignatureRef.current = null;
        usersLoadedRef.current = false;
        inFlightUsersLoadRef.current = null;
        setCurrentUser(EMPTY_USER);
        setUsers([]);
        setBookings([]);
        setBookingsTotalCount(0);
        setBookingsHasMore(false);
        setBookingsNextCursor(null);
        setApiError(null);
        return;
      }

      if (lastHydratedUidRef.current !== fbUser.uid) {
        lastHydratedUidRef.current = fbUser.uid;
        void hydrateFromBackend();
      }
    });
    return () => {
      unsubscribe();
      hydrationAbortControllerRef.current?.abort();
      usersLoadAbortRef.current?.abort();
      for (const abortController of floorLoadAbortsRef.current.values()) {
        abortController.abort();
      }
      floorLoadAbortsRef.current.clear();
      inFlightFloorLoadsRef.current.clear();
    };
  }, [hydrateFromBackend]);

  const upsertUser = useCallback(
    (user: User, options?: { skipPersist?: boolean }) => {
      const previousUser = currentUserRef.current;

      setUsers(prev => {
        const idx = prev.findIndex(
          u =>
            u.id === user.id ||
            (Boolean(u.email) && u.email!.toLowerCase() === user.email.toLowerCase())
        );
        if (idx === -1) {
          return [...prev, user];
        }
        const next = [...prev];
        next[idx] = { ...next[idx], ...user };
        return next;
      });
      setCurrentUser(user);

      const isCustomUserCreate = user.id.startsWith('usr-custom-');
      const syncSignature = JSON.stringify({
        id: user.id,
        email: user.email.trim().toLowerCase(),
        name: user.name,
        department: user.department,
        jobTitle: user.jobTitle,
        avatarColor: user.avatarColor,
        role: user.role,
      });

      if (options?.skipPersist) {
        if (!isCustomUserCreate) {
          lastSyncedUserSignatureRef.current = syncSignature;
        }
        return;
      }

      if (!isCustomUserCreate && lastSyncedUserSignatureRef.current === syncSignature) {
        return;
      }

      if (!isCustomUserCreate) {
        lastSyncedUserSignatureRef.current = syncSignature;
      }

      void runAuthenticatedApi(
        () => (isCustomUserCreate ? createUserApi(user) : upsertCurrentUser(user)),
        () => {
          if (!isCustomUserCreate && lastSyncedUserSignatureRef.current === syncSignature) {
            lastSyncedUserSignatureRef.current = null;
          }
        }
      ).then(saved => {
        if (saved) {
          if (!isCustomUserCreate) {
            lastSyncedUserSignatureRef.current = JSON.stringify({
              id: saved.id,
              email: saved.email.trim().toLowerCase(),
              name: saved.name,
              department: saved.department,
              jobTitle: saved.jobTitle,
              avatarColor: saved.avatarColor,
              role: saved.role,
            });
          }
          setUsers(prev => {
            const idx = prev.findIndex(
              u =>
                u.id === saved.id ||
                (Boolean(u.email) && u.email!.toLowerCase() === saved.email.toLowerCase())
            );
            if (idx === -1) return [...prev, saved];
            const next = [...prev];
            next[idx] = saved;
            return next;
          });
          setCurrentUser(saved);

          const hasMaterialAnalyticsChange =
            isCustomUserCreate ||
            saved.id !== previousUser.id ||
            saved.role !== previousUser.role ||
            saved.department !== previousUser.department;

          if (hasMaterialAnalyticsChange) {
            bumpDataVersion();
          }
        }
      });
    },
    [runAuthenticatedApi, bumpDataVersion]
  );

  return {
    users,
    setUsers,
    ensureUsersLoaded,
    ensureFloorLoaded,
    currentUser,
    setCurrentUser,
    upsertUser,
    locations,
    setLocations,
    currentLocationId,
    setCurrentLocationId,
    currentFloorId,
    setCurrentFloorId,
    desks,
    setDesks,
    bookings,
    setBookings,
    bookingsTotalCount,
    bookingsHasMore,
    isLoadingMoreBookings,
    loadMoreBookings,
    selectedDate,
    setSelectedDate,
    selectedSlot,
    setSelectedSlot,
    isHydrating,
    apiError,
    setApiError,
    clearApiError,
    dataVersion,
    bumpDataVersion,
    runAuthenticatedApi,
    hydrateFromBackend,
  };
}
