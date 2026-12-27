import { useState, useEffect, useCallback, useRef } from 'react';
import type { ColleaguePresence, Location, SlotAvailability, UserStats } from '../types/deskBooking';
import {
  DEFAULT_SLOT_AVAILABILITY,
  DEFAULT_USER_STATS,
  type LocationOccupancy,
} from '../context/deskBookingTypes';
import { formatIsoDate, getTodayIsoDate } from '../utils/dateUtils';
import { getCurrentIdToken } from '../services/authService';
import {
  fetchDesksAvailability,
  fetchLocationColleagues,
  fetchLocationOccupancy,
  fetchLocationOccupancyRange,
  fetchUserStats,
  fetchWorkspaceAnalytics,
  isAbortError,
} from '../services/apiClient';

export const ANALYTICS_CACHE_TTL_MS = 60_000;
export const MAX_AVAILABILITY_DATE_ENTRIES = 30;
export const MAX_OCCUPANCY_LOCATION_ENTRIES = 10;
export const MAX_COLLEAGUES_ENTRIES = 30;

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
  colleaguesByKey: Record<string, ColleaguePresence[]>;
}

export interface InvalidateBookingAnalyticsParams {
  locationId: string;
  date: string;
  userId?: string;
}

interface CacheBucketMeta {
  fetchedAt: number;
  version: number;
  keys: string[];
}

interface SimpleCacheMeta {
  fetchedAt: number;
  version: number;
}

export function buildAvailabilityCacheKey(deskId: string, date: string): string {
  return `${date}:${deskId}`;
}

export function buildLocationDateCacheKey(locationId: string, date: string): string {
  return `${locationId}:${date}`;
}

function getRangeEndIso(todayIso: string, advanceDays: number): string {
  const endDate = new Date(`${todayIso}T00:00:00`);
  endDate.setDate(endDate.getDate() + Math.max(1, advanceDays || 30) - 1);
  return formatIsoDate(endDate);
}

function touchLruEntry<K, V>(map: Map<K, V>, key: K, value: V): void {
  if (map.has(key)) {
    map.delete(key);
  }
  map.set(key, value);
}

function collectEvictedKeys(
  map: Map<string, CacheBucketMeta>,
  maxEntries: number
): string[] {
  const evictedKeys: string[] = [];
  while (map.size > maxEntries) {
    const oldestKey = map.keys().next().value;
    if (oldestKey === undefined) break;
    const evictedMeta = map.get(oldestKey);
    map.delete(oldestKey);
    if (!evictedMeta) continue;

    for (const key of evictedMeta.keys) {
      let stillReferenced = false;
      for (const remaining of map.values()) {
        if (remaining.keys.includes(key)) {
          stillReferenced = true;
          break;
        }
      }
      if (!stillReferenced) {
        evictedKeys.push(key);
      }
    }
  }
  return evictedKeys;
}

export async function loadWorkspaceAnalyticsSnapshot(params: {
  currentLocationId: string;
  advanceBookingDaysLimit: number;
  selectedDate: string;
  currentUserId: string;
  includeAvailability?: boolean;
  includeOccupancy?: boolean;
  includeColleagues?: boolean;
  includeUserStats?: boolean;
  signal?: AbortSignal;
}): Promise<WorkspaceAnalyticsSnapshot | null> {
  if (params.signal?.aborted) return null;

  const token = await getCurrentIdToken();
  if (!token || params.signal?.aborted) return null;

  const {
    currentLocationId,
    advanceBookingDaysLimit,
    selectedDate,
    currentUserId,
    includeAvailability,
    includeOccupancy,
    includeColleagues,
    includeUserStats,
    signal,
  } = params;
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
    includeAvailability,
    includeOccupancy,
    includeColleagues,
    includeUserStats,
  };
  const response = signal
    ? await fetchWorkspaceAnalytics(queryParams, { signal })
    : await fetchWorkspaceAnalytics(queryParams);

  const availabilityByKey: Record<string, SlotAvailability> = {};
  const occupancyByKey: Record<string, LocationOccupancy> = {};
  const userStatsByUserId: Record<string, UserStats> = {};
  const colleaguesByKey: Record<string, ColleaguePresence[]> = {};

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
  const [colleaguesByKey, setColleaguesByKey] = useState<Record<string, ColleaguePresence[]>>({});

  const availabilityDateMetaRef = useRef<Map<string, CacheBucketMeta>>(new Map());
  const occupancyLocationMetaRef = useRef<Map<string, CacheBucketMeta>>(new Map());
  const colleaguesMetaRef = useRef<Map<string, SimpleCacheMeta>>(new Map());
  const userStatsMetaRef = useRef<Map<string, SimpleCacheMeta>>(new Map());
  const requestedUserStatsIdsRef = useRef<Set<string>>(new Set());

  const occupancyAbortRef = useRef<AbortController | null>(null);
  const availabilityAbortRef = useRef<AbortController | null>(null);
  const userStatsAbortRef = useRef<AbortController | null>(null);
  const colleaguesAbortRef = useRef<AbortController | null>(null);

  const prevUserIdRef = useRef<string>(currentUserId);
  const currentUserIdRef = useRef<string>(currentUserId);
  currentUserIdRef.current = currentUserId;

  const dataVersionRef = useRef<number>(dataVersion);
  dataVersionRef.current = dataVersion;
  const lastStatsDataVersionRef = useRef<number>(dataVersion);

  const activeLocation = locations.find(l => l.id === currentLocationId) || locations[0];
  const advanceBookingDaysLimit = activeLocation?.advanceBookingDaysLimit ?? 30;

  const applyAvailabilityBucket = useCallback(
    (locationId: string, date: string, deskMap: Record<string, SlotAvailability>, version: number) => {
      const bucketKey = buildLocationDateCacheKey(locationId, date);
      const addedKeys: string[] = [];
      const entries: Record<string, SlotAvailability> = {};

      for (const [deskId, availability] of Object.entries(deskMap)) {
        const cacheKey = buildAvailabilityCacheKey(deskId, date);
        entries[cacheKey] = availability;
        addedKeys.push(cacheKey);
      }

      const previousMeta = availabilityDateMetaRef.current.get(bucketKey);
      touchLruEntry(availabilityDateMetaRef.current, bucketKey, {
        fetchedAt: Date.now(),
        version,
        keys: addedKeys,
      });

      const removedKeys = new Set<string>(collectEvictedKeys(availabilityDateMetaRef.current, MAX_AVAILABILITY_DATE_ENTRIES));
      if (previousMeta) {
        const nextKeySet = new Set(addedKeys);
        for (const oldKey of previousMeta.keys) {
          if (!nextKeySet.has(oldKey)) {
            removedKeys.add(oldKey);
          }
        }
      }

      setAvailabilityByKey(prev => {
        if (addedKeys.length === 0 && removedKeys.size === 0) {
          return prev;
        }
        const next = { ...prev, ...entries };
        for (const key of removedKeys) {
          delete next[key];
        }
        return next;
      });
    },
    []
  );

  const applyOccupancyBucket = useCallback(
    (locationId: string, occupancyByDate: Record<string, LocationOccupancy>, version: number) => {
      const addedKeys: string[] = [];
      const entries: Record<string, LocationOccupancy> = {};

      for (const [date, occ] of Object.entries(occupancyByDate)) {
        const cacheKey = buildLocationDateCacheKey(locationId, date);
        entries[cacheKey] = occ;
        addedKeys.push(cacheKey);
      }

      const previousMeta = occupancyLocationMetaRef.current.get(locationId);
      touchLruEntry(occupancyLocationMetaRef.current, locationId, {
        fetchedAt: Date.now(),
        version,
        keys: addedKeys,
      });

      const removedKeys = new Set<string>(
        collectEvictedKeys(occupancyLocationMetaRef.current, MAX_OCCUPANCY_LOCATION_ENTRIES)
      );
      if (previousMeta) {
        const nextKeySet = new Set(addedKeys);
        for (const oldKey of previousMeta.keys) {
          if (!nextKeySet.has(oldKey)) {
            removedKeys.add(oldKey);
          }
        }
      }

      setOccupancyByKey(prev => {
        if (addedKeys.length === 0 && removedKeys.size === 0) {
          return prev;
        }
        const next = { ...prev, ...entries };
        for (const key of removedKeys) {
          delete next[key];
        }
        return next;
      });
    },
    []
  );

  const applyColleaguesEntry = useCallback(
    (locationId: string, date: string, list: ColleaguePresence[], version: number) => {
      const cacheKey = buildLocationDateCacheKey(locationId, date);
      touchLruEntry(colleaguesMetaRef.current, cacheKey, {
        fetchedAt: Date.now(),
        version,
      });

      const evictedKeys: string[] = [];
      while (colleaguesMetaRef.current.size > MAX_COLLEAGUES_ENTRIES) {
        const oldestKey = colleaguesMetaRef.current.keys().next().value;
        if (oldestKey === undefined) break;
        colleaguesMetaRef.current.delete(oldestKey);
        evictedKeys.push(oldestKey);
      }

      setColleaguesByKey(prev => {
        const next = { ...prev, [cacheKey]: list };
        for (const key of evictedKeys) {
          delete next[key];
        }
        return next;
      });
    },
    []
  );

  const fetchAndStoreUserStats = useCallback(
    async (userId: string, version: number, signal?: AbortSignal) => {
      if (!userId || signal?.aborted) return;

      const token = await getCurrentIdToken();
      if (!token || signal?.aborted || currentUserIdRef.current !== userId) return;

      const todayIso = getTodayIsoDate();
      const stats = await fetchUserStats(
        userId,
        { referenceDate: todayIso, month: todayIso.slice(0, 7) },
        signal ? { signal } : undefined
      );

      if (signal?.aborted || currentUserIdRef.current !== userId) return;

      userStatsMetaRef.current.set(userId, { fetchedAt: Date.now(), version });
      setUserStatsByUserId(prev => ({ ...prev, [userId]: stats }));
    },
    []
  );

  // Clear all caches and abort active requests on sign-out or user switch
  useEffect(() => {
    const prevUserId = prevUserIdRef.current;
    prevUserIdRef.current = currentUserId;

    if (!currentUserId || (prevUserId && prevUserId !== currentUserId)) {
      occupancyAbortRef.current?.abort();
      availabilityAbortRef.current?.abort();
      userStatsAbortRef.current?.abort();
      colleaguesAbortRef.current?.abort();
      occupancyAbortRef.current = null;
      availabilityAbortRef.current = null;
      userStatsAbortRef.current = null;
      colleaguesAbortRef.current = null;

      availabilityDateMetaRef.current.clear();
      occupancyLocationMetaRef.current.clear();
      colleaguesMetaRef.current.clear();
      userStatsMetaRef.current.clear();
      requestedUserStatsIdsRef.current.clear();

      setAvailabilityByKey({});
      setOccupancyByKey({});
      setUserStatsByUserId({});
      setColleaguesByKey({});
    }
  }, [currentUserId]);

  // Effect 1: Occupancy range per (locationId, dataVersion) — independent of selectedDate
  useEffect(() => {
    if (!currentLocationId || !currentUserId) return;

    const cachedMeta = occupancyLocationMetaRef.current.get(currentLocationId);
    if (
      cachedMeta &&
      cachedMeta.version === dataVersion &&
      Date.now() - cachedMeta.fetchedAt < ANALYTICS_CACHE_TTL_MS
    ) {
      touchLruEntry(occupancyLocationMetaRef.current, currentLocationId, cachedMeta);
      return;
    }

    const controller = new AbortController();
    occupancyAbortRef.current?.abort();
    occupancyAbortRef.current = controller;
    const activeUserId = currentUserId;

    const timerId = setTimeout(() => {
      void (async () => {
        if (controller.signal.aborted) return;
        const token = await getCurrentIdToken();
        if (!token || controller.signal.aborted || currentUserIdRef.current !== activeUserId) return;

        const todayIso = getTodayIsoDate();
        const rangeEndIso = getRangeEndIso(todayIso, advanceBookingDaysLimit);
        const occupancyByDate = await fetchLocationOccupancyRange(
          currentLocationId,
          todayIso,
          rangeEndIso,
          { signal: controller.signal }
        );

        if (controller.signal.aborted || currentUserIdRef.current !== activeUserId) return;
        applyOccupancyBucket(currentLocationId, occupancyByDate, dataVersion);
      })().catch(err => {
        if (controller.signal.aborted || isAbortError(err)) return;
      });
    }, 0);

    return () => {
      clearTimeout(timerId);
      controller.abort();
      if (occupancyAbortRef.current === controller) {
        occupancyAbortRef.current = null;
      }
    };
  }, [currentLocationId, advanceBookingDaysLimit, currentUserId, dataVersion, applyOccupancyBucket]);

  // Effect 2: Selected-date desk availability with TTL & LRU cache
  useEffect(() => {
    if (!currentLocationId || !selectedDate || !currentUserId) return;

    const bucketKey = buildLocationDateCacheKey(currentLocationId, selectedDate);
    const cachedMeta = availabilityDateMetaRef.current.get(bucketKey);
    if (
      cachedMeta &&
      cachedMeta.version === dataVersion &&
      Date.now() - cachedMeta.fetchedAt < ANALYTICS_CACHE_TTL_MS
    ) {
      touchLruEntry(availabilityDateMetaRef.current, bucketKey, cachedMeta);
      return;
    }

    const controller = new AbortController();
    availabilityAbortRef.current?.abort();
    availabilityAbortRef.current = controller;
    const activeUserId = currentUserId;

    const timerId = setTimeout(() => {
      void (async () => {
        if (controller.signal.aborted) return;
        const token = await getCurrentIdToken();
        if (!token || controller.signal.aborted || currentUserIdRef.current !== activeUserId) return;

        const deskMap = await fetchDesksAvailability(
          { locationId: currentLocationId, date: selectedDate },
          { signal: controller.signal }
        );

        if (controller.signal.aborted || currentUserIdRef.current !== activeUserId) return;
        applyAvailabilityBucket(currentLocationId, selectedDate, deskMap, dataVersion);
      })().catch(err => {
        if (controller.signal.aborted || isAbortError(err)) return;
      });
    }, 0);

    return () => {
      clearTimeout(timerId);
      controller.abort();
      if (availabilityAbortRef.current === controller) {
        availabilityAbortRef.current = null;
      }
    };
  }, [currentLocationId, selectedDate, currentUserId, dataVersion, applyAvailabilityBucket]);

  // Effect 3: Refresh userStats on global dataVersion change only if already requested
  useEffect(() => {
    if (lastStatsDataVersionRef.current === dataVersion) return;
    lastStatsDataVersionRef.current = dataVersion;

    if (!currentUserId || !requestedUserStatsIdsRef.current.has(currentUserId)) {
      return;
    }

    userStatsMetaRef.current.delete(currentUserId);
    const controller = new AbortController();
    userStatsAbortRef.current?.abort();
    userStatsAbortRef.current = controller;

    void fetchAndStoreUserStats(currentUserId, dataVersion, controller.signal).catch(err => {
      if (controller.signal.aborted || isAbortError(err)) return;
    });

    return () => {
      controller.abort();
      if (userStatsAbortRef.current === controller) {
        userStatsAbortRef.current = null;
      }
    };
  }, [dataVersion, currentUserId, fetchAndStoreUserStats]);

  // Cleanup any outstanding on-demand requests on unmount
  useEffect(() => {
    return () => {
      occupancyAbortRef.current?.abort();
      availabilityAbortRef.current?.abort();
      userStatsAbortRef.current?.abort();
      colleaguesAbortRef.current?.abort();
    };
  }, []);

  const ensureUserStats = useCallback(
    (userId: string) => {
      if (!userId || userId !== currentUserIdRef.current) return;
      requestedUserStatsIdsRef.current.add(userId);

      const meta = userStatsMetaRef.current.get(userId);
      const version = dataVersionRef.current;
      if (
        meta &&
        meta.version === version &&
        Date.now() - meta.fetchedAt < ANALYTICS_CACHE_TTL_MS
      ) {
        return;
      }

      const controller = new AbortController();
      userStatsAbortRef.current?.abort();
      userStatsAbortRef.current = controller;

      void fetchAndStoreUserStats(userId, version, controller.signal).catch(err => {
        if (controller.signal.aborted || isAbortError(err)) return;
      });
    },
    [fetchAndStoreUserStats]
  );

  const ensureDateAvailability = useCallback(
    (locationId: string, date: string) => {
      if (!locationId || !date || !currentUserIdRef.current) return;

      const bucketKey = buildLocationDateCacheKey(locationId, date);
      const meta = availabilityDateMetaRef.current.get(bucketKey);
      const version = dataVersionRef.current;
      if (
        meta &&
        meta.version === version &&
        Date.now() - meta.fetchedAt < ANALYTICS_CACHE_TTL_MS
      ) {
        touchLruEntry(availabilityDateMetaRef.current, bucketKey, meta);
        return;
      }

      const activeUserId = currentUserIdRef.current;
      void (async () => {
        const token = await getCurrentIdToken();
        if (!token || currentUserIdRef.current !== activeUserId) return;

        const deskMap = await fetchDesksAvailability({ locationId, date });
        if (currentUserIdRef.current !== activeUserId) return;

        applyAvailabilityBucket(locationId, date, deskMap, version);
      })().catch(() => {
        // Non-blocking on-demand prefetch
      });
    },
    [applyAvailabilityBucket]
  );

  const ensureColleagues = useCallback(
    (locationId: string, date: string) => {
      if (!locationId || !date || !currentUserIdRef.current) return;

      const cacheKey = buildLocationDateCacheKey(locationId, date);
      const meta = colleaguesMetaRef.current.get(cacheKey);
      const version = dataVersionRef.current;
      if (
        meta &&
        meta.version === version &&
        Date.now() - meta.fetchedAt < ANALYTICS_CACHE_TTL_MS
      ) {
        touchLruEntry(colleaguesMetaRef.current, cacheKey, meta);
        return;
      }

      const controller = new AbortController();
      colleaguesAbortRef.current?.abort();
      colleaguesAbortRef.current = controller;
      const activeUserId = currentUserIdRef.current;

      void (async () => {
        const token = await getCurrentIdToken();
        if (!token || controller.signal.aborted || currentUserIdRef.current !== activeUserId) return;

        const list = await fetchLocationColleagues(locationId, date, {
          signal: controller.signal,
        });
        if (controller.signal.aborted || currentUserIdRef.current !== activeUserId) return;

        applyColleaguesEntry(locationId, date, list, version);
      })().catch(err => {
        if (controller.signal.aborted || isAbortError(err)) return;
      });
    },
    [applyColleaguesEntry]
  );

  const invalidateBookingAnalytics = useCallback(
    ({ locationId, date, userId }: InvalidateBookingAnalyticsParams) => {
      const activeUserId = currentUserIdRef.current;
      if (!activeUserId) return;

      const version = dataVersionRef.current;
      const bucketKey = locationId && date ? buildLocationDateCacheKey(locationId, date) : '';
      const shouldRefreshColleagues = Boolean(bucketKey && colleaguesMetaRef.current.has(bucketKey));

      if (bucketKey) {
        availabilityDateMetaRef.current.delete(bucketKey);
        colleaguesMetaRef.current.delete(bucketKey);
      }

      const shouldRefreshUserStats = Boolean(
        userId && userId === activeUserId && requestedUserStatsIdsRef.current.has(userId)
      );
      if (userId && userId === activeUserId) {
        userStatsMetaRef.current.delete(userId);
      }

      void (async () => {
        const token = await getCurrentIdToken();
        if (!token || currentUserIdRef.current !== activeUserId) return;

        const tasks: Promise<void>[] = [];

        if (locationId && date) {
          tasks.push(
            fetchDesksAvailability({ locationId, date })
              .then(deskMap => {
                if (currentUserIdRef.current !== activeUserId) return;
                applyAvailabilityBucket(locationId, date, deskMap, version);
              })
              .catch(() => {})
          );

          tasks.push(
            fetchLocationOccupancy(locationId, date)
              .then(occ => {
                if (currentUserIdRef.current !== activeUserId) return;
                setOccupancyByKey(prev => ({
                  ...prev,
                  [bucketKey]: occ,
                }));
              })
              .catch(() => {})
          );

          if (shouldRefreshColleagues) {
            tasks.push(
              fetchLocationColleagues(locationId, date)
                .then(list => {
                  if (currentUserIdRef.current !== activeUserId) return;
                  applyColleaguesEntry(locationId, date, list, version);
                })
                .catch(() => {})
            );
          }
        }

        if (shouldRefreshUserStats && userId) {
          tasks.push(fetchAndStoreUserStats(userId, version).catch(() => {}));
        }

        await Promise.all(tasks);
      })();
    },
    [applyAvailabilityBucket, applyColleaguesEntry, fetchAndStoreUserStats]
  );

  const pruneLocationCache = useCallback((locationId: string) => {
    if (!locationId) return;
    const prefix = `${locationId}:`;

    occupancyLocationMetaRef.current.delete(locationId);
    setOccupancyByKey(prev => {
      let changed = false;
      const next = { ...prev };
      for (const key of Object.keys(next)) {
        if (key.startsWith(prefix)) {
          delete next[key];
          changed = true;
        }
      }
      return changed ? next : prev;
    });

    for (const key of Array.from(colleaguesMetaRef.current.keys())) {
      if (key.startsWith(prefix)) {
        colleaguesMetaRef.current.delete(key);
      }
    }
    setColleaguesByKey(prev => {
      let changed = false;
      const next = { ...prev };
      for (const key of Object.keys(next)) {
        if (key.startsWith(prefix)) {
          delete next[key];
          changed = true;
        }
      }
      return changed ? next : prev;
    });

    const removedAvailKeys: string[] = [];
    for (const [bucketKey, meta] of Array.from(availabilityDateMetaRef.current.entries())) {
      if (!bucketKey.startsWith(prefix)) continue;
      availabilityDateMetaRef.current.delete(bucketKey);
      for (const k of meta.keys) {
        let stillReferenced = false;
        for (const remaining of availabilityDateMetaRef.current.values()) {
          if (remaining.keys.includes(k)) {
            stillReferenced = true;
            break;
          }
        }
        if (!stillReferenced) {
          removedAvailKeys.push(k);
        }
      }
    }
    if (removedAvailKeys.length > 0) {
      setAvailabilityByKey(prev => {
        const next = { ...prev };
        for (const key of removedAvailKeys) {
          delete next[key];
        }
        return next;
      });
    }
  }, []);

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
    (locationId: string, date: string): ColleaguePresence[] => {
      return colleaguesByKey[buildLocationDateCacheKey(locationId, date)] ?? [];
    },
    [colleaguesByKey]
  );

  return {
    getDeskAvailability,
    getLocationOccupancy,
    getUserStats,
    getColleaguesInOfficeToday,
    ensureUserStats,
    ensureDateAvailability,
    ensureColleagues,
    invalidateBookingAnalytics,
    pruneLocationCache,
  };
}
