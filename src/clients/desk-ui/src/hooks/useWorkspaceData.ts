import { useState, useEffect, useCallback, useRef } from 'react';
import type { Booking, Desk, Location, SlotType, User } from '../types/deskBooking';
import { EMPTY_USER, type DeskBookingProviderProps } from '../context/deskBookingTypes';
import { formatIsoDate, getTodayIsoDate } from '../utils/dateUtils';
import { getCurrentIdToken, subscribeToAuthChanges } from '../services/authService';
import {
  ApiError,
  createUserApi,
  fetchBookings,
  fetchDesks,
  fetchLocations,
  fetchUsers,
  upsertCurrentUser,
} from '../services/apiClient';

export const DEFAULT_BOOKINGS_LOOKBACK_DAYS = 90;
export const DEFAULT_BOOKINGS_HYDRATION_LIMIT = 500;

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

  const [users, setUsers] = useState<User[]>(initialUsers);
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
  const [selectedDate, setSelectedDate] = useState<string>(() => getTodayIsoDate());
  const [selectedSlot, setSelectedSlot] = useState<SlotType>('full_day');
  const [isHydrating, setIsHydrating] = useState<boolean>(false);
  const [apiError, setApiError] = useState<string | null>(null);
  const [dataVersion, setDataVersion] = useState<number>(0);

  const inFlightHydrationRef = useRef<Promise<void> | null>(null);
  const lastHydratedUidRef = useRef<string | null>(null);
  const lastSyncedUserSignatureRef = useRef<string | null>(null);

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

    const task = (async () => {
      setIsHydrating(true);
      setApiError(null);
      try {
        const startDate = getBookingsLookbackIsoDate(getTodayIsoDate());
        const [remoteUsers, remoteLocations, remoteDesks, remoteBookings] = await Promise.all([
          fetchUsers(),
          fetchLocations(),
          fetchDesks(),
          fetchBookings({
            startDate,
            limit: DEFAULT_BOOKINGS_HYDRATION_LIMIT,
          }),
        ]);

        setUsers(remoteUsers);
        setLocations(remoteLocations);
        setDesks(remoteDesks);
        setBookings(remoteBookings);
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
        lastHydratedUidRef.current = null;
        setApiError(
          extractApiErrorMessage(err, 'Unable to load workspace data from booking-api.')
        );
      } finally {
        setIsHydrating(false);
        inFlightHydrationRef.current = null;
      }
    })();

    inFlightHydrationRef.current = task;
    return task;
  }, [bumpDataVersion]);

  useEffect(() => {
    const unsubscribe = subscribeToAuthChanges(fbUser => {
      if (!fbUser) {
        lastHydratedUidRef.current = null;
        lastSyncedUserSignatureRef.current = null;
        return;
      }

      if (lastHydratedUidRef.current !== fbUser.uid) {
        lastHydratedUidRef.current = fbUser.uid;
        void hydrateFromBackend();
      }
    });
    return () => {
      unsubscribe();
    };
  }, [hydrateFromBackend]);

  const upsertUser = useCallback(
    (user: User) => {
      setUsers(prev => {
        const idx = prev.findIndex(
          u => u.id === user.id || u.email.toLowerCase() === user.email.toLowerCase()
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
              u => u.id === saved.id || u.email.toLowerCase() === saved.email.toLowerCase()
            );
            if (idx === -1) return [...prev, saved];
            const next = [...prev];
            next[idx] = saved;
            return next;
          });
          setCurrentUser(saved);
          bumpDataVersion();
        }
      });
    },
    [runAuthenticatedApi, bumpDataVersion]
  );

  return {
    users,
    setUsers,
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
