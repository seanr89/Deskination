import { useState, useEffect, useCallback } from 'react';
import type { Booking, Location, SlotAvailability, UserStats } from '../types/deskBooking';
import {
  DEFAULT_SLOT_AVAILABILITY,
  DEFAULT_USER_STATS,
  type LocationOccupancy,
} from '../context/deskBookingTypes';
import { getTodayIsoDate } from '../utils/dateUtils';
import { getCurrentIdToken } from '../services/authService';
import { fetchWorkspaceAnalytics, isAbortError } from '../services/apiClient';

export interface WorkspaceAnalyticsParams {
  currentLocationId: string;
  locations: Location[];
  selectedDate: string;
  currentUserId: string;
  dataVersion: number;
}

export interface WorkspaceAnalyticsSnapshot {
  availabilityByKey: Record<string, SlotAvailability>;
  occupancyByKey: Record<string, LocationOccupancy>;
  userStatsByUserId: Record<string, UserStats>;
  colleaguesByKey: Record<string, Booking[]>;
}

export function buildAvailabilityCacheKey(deskId: string, date: string): string {
  return `${date}:${deskId}`;
}

export function buildLocationDateCacheKey(locationId: string, date: string): string {
  return `${locationId}:${date}`;
}

export async function loadWorkspaceAnalyticsSnapshot(params: {
  currentLocationId: string;
  advanceBookingDaysLimit: number;
  selectedDate: string;
  currentUserId: string;
  signal?: AbortSignal;
}): Promise<WorkspaceAnalyticsSnapshot | null> {
  if (params.signal?.aborted) return null;

  const token = await getCurrentIdToken();
  if (!token || params.signal?.aborted) return null;

  const { currentLocationId, advanceBookingDaysLimit, selectedDate, currentUserId, signal } = params;
  if (!currentLocationId && !currentUserId) {
    return {
      availabilityByKey: {},
      occupancyByKey: {},
      userStatsByUserId: {},
      colleaguesByKey: {},
    };
  }

  const todayIso = getTodayIsoDate();
  const queryParams = {
    locationId: currentLocationId || undefined,
    selectedDate: selectedDate || undefined,
    todayDate: todayIso,
    advanceDays: Math.max(1, advanceBookingDaysLimit || 30),
    userId: currentUserId || undefined,
  };
  const response = signal
    ? await fetchWorkspaceAnalytics(queryParams, { signal })
    : await fetchWorkspaceAnalytics(queryParams);

  const availabilityByKey: Record<string, SlotAvailability> = {};
  const occupancyByKey: Record<string, LocationOccupancy> = {};
  const userStatsByUserId: Record<string, UserStats> = {};
  const colleaguesByKey: Record<string, Booking[]> = {};

  for (const [date, deskMap] of Object.entries(response.availabilityByDate ?? {})) {
    for (const [deskId, availability] of Object.entries(deskMap)) {
      availabilityByKey[buildAvailabilityCacheKey(deskId, date)] = availability;
    }
  }

  if (currentLocationId) {
    for (const [date, occ] of Object.entries(response.occupancyByDate ?? {})) {
      occupancyByKey[buildLocationDateCacheKey(currentLocationId, date)] = occ;
    }

    for (const [date, list] of Object.entries(response.colleaguesByDate ?? {})) {
      colleaguesByKey[buildLocationDateCacheKey(currentLocationId, date)] = list;
    }
  }

  if (currentUserId && response.userStats) {
    userStatsByUserId[currentUserId] = response.userStats;
  }

  return {
    availabilityByKey,
    occupancyByKey,
    userStatsByUserId,
    colleaguesByKey,
  };
}

export function useWorkspaceAnalytics({
  currentLocationId,
  locations,
  selectedDate,
  currentUserId,
  dataVersion,
}: WorkspaceAnalyticsParams) {
  const [availabilityByKey, setAvailabilityByKey] = useState<Record<string, SlotAvailability>>({});
  const [occupancyByKey, setOccupancyByKey] = useState<Record<string, LocationOccupancy>>({});
  const [userStatsByUserId, setUserStatsByUserId] = useState<Record<string, UserStats>>({});
  const [colleaguesByKey, setColleaguesByKey] = useState<Record<string, Booking[]>>({});

  const activeLocation = locations.find(l => l.id === currentLocationId) || locations[0];
  const advanceBookingDaysLimit = activeLocation?.advanceBookingDaysLimit ?? 30;

  useEffect(() => {
    if (!currentLocationId && !currentUserId) return;

    const controller = new AbortController();
    // Coalesce back-to-back state updates (e.g. initial hydration + user upsert) into one request
    const timerId = setTimeout(() => {
      void loadWorkspaceAnalyticsSnapshot({
        currentLocationId,
        advanceBookingDaysLimit,
        selectedDate,
        currentUserId,
        signal: controller.signal,
      })
        .then(snapshot => {
          if (controller.signal.aborted || !snapshot) return;
          setAvailabilityByKey(prev => ({ ...prev, ...snapshot.availabilityByKey }));
          setOccupancyByKey(prev => ({ ...prev, ...snapshot.occupancyByKey }));
          setUserStatsByUserId(prev => ({ ...prev, ...snapshot.userStatsByUserId }));
          setColleaguesByKey(prev => ({ ...prev, ...snapshot.colleaguesByKey }));
        })
        .catch(err => {
          if (controller.signal.aborted || isAbortError(err)) return;
          // Primary API/hydration errors are surfaced via useWorkspaceData.apiError
        });
    }, 0);

    return () => {
      clearTimeout(timerId);
      controller.abort();
    };
  }, [currentLocationId, advanceBookingDaysLimit, selectedDate, currentUserId, dataVersion]);

  const getDeskAvailability = useCallback(
    (deskId: string, date: string): SlotAvailability => {
      return availabilityByKey[buildAvailabilityCacheKey(deskId, date)] ?? DEFAULT_SLOT_AVAILABILITY;
    },
    [availabilityByKey]
  );

  const getLocationOccupancy = useCallback(
    (locationId: string, date: string): LocationOccupancy => {
      return occupancyByKey[buildLocationDateCacheKey(locationId, date)] ?? {
        total: 0,
        booked: 0,
        rate: 0,
      };
    },
    [occupancyByKey]
  );

  const getUserStats = useCallback(
    (userId: string): UserStats => {
      return userStatsByUserId[userId] ?? DEFAULT_USER_STATS;
    },
    [userStatsByUserId]
  );

  const getColleaguesInOfficeToday = useCallback(
    (locationId: string, date: string): Booking[] => {
      return colleaguesByKey[buildLocationDateCacheKey(locationId, date)] ?? [];
    },
    [colleaguesByKey]
  );

  return {
    getDeskAvailability,
    getLocationOccupancy,
    getUserStats,
    getColleaguesInOfficeToday,
  };
}
