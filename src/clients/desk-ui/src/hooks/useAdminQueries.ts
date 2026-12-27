import { useEffect, useState } from 'react';
import { getCurrentIdToken } from '../services/authService';
import {
  ApiError,
  fetchBookingsPage,
  fetchDailyOccupancyReport,
  fetchDesksPage,
  isAbortError,
  type PaginatedResponse,
} from '../services/apiClient';
import type {
  Booking,
  BookingStatus,
  DailyOccupancyReportResponse,
  Desk,
  DeskAllocationType,
} from '../types/deskBooking';

export const ADMIN_TABLE_PAGE_SIZE = 25;

export interface AsyncQueryState<T> {
  data: T | null;
  isLoading: boolean;
  error: string | null;
}

function toErrorMessage(err: unknown, fallback: string): string {
  if (err instanceof ApiError) {
    return err.serverMessage || err.message;
  }
  if (err instanceof Error && err.message) {
    return err.message;
  }
  return fallback;
}

export interface UseAdminBookingsQueryParams {
  enabled: boolean;
  locationId?: string;
  status?: BookingStatus;
  date?: string;
  search?: string;
  page: number;
  pageSize?: number;
  refreshKey?: number;
}

export function useAdminBookingsQuery({
  enabled,
  locationId,
  status,
  date,
  search,
  page,
  pageSize = ADMIN_TABLE_PAGE_SIZE,
  refreshKey = 0,
}: UseAdminBookingsQueryParams): AsyncQueryState<PaginatedResponse<Booking>> {
  const [data, setData] = useState<PaginatedResponse<Booking> | null>(null);
  const [isLoading, setIsLoading] = useState<boolean>(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!enabled) {
      setIsLoading(false);
      return;
    }

    const controller = new AbortController();
    const { signal } = controller;

    const run = async () => {
      setIsLoading(true);
      setError(null);
      try {
        const token = await getCurrentIdToken();
        if (!token || signal.aborted) {
          return;
        }

        const safePage = Math.max(1, page);
        const result = await fetchBookingsPage(
          {
            locationId: locationId && locationId !== 'all' ? locationId : undefined,
            status,
            date: date || undefined,
            search: search?.trim() || undefined,
            limit: pageSize,
            offset: (safePage - 1) * pageSize,
          },
          { signal }
        );

        if (!signal.aborted) {
          setData(result);
        }
      } catch (err) {
        if (signal.aborted || isAbortError(err)) {
          return;
        }
        setError(toErrorMessage(err, 'Unable to load bookings from booking-api.'));
      } finally {
        if (!signal.aborted) {
          setIsLoading(false);
        }
      }
    };

    void run();
    return () => {
      controller.abort();
    };
  }, [enabled, locationId, status, date, search, page, pageSize, refreshKey]);

  return { data, isLoading, error };
}

export interface UseAdminDesksQueryParams {
  enabled: boolean;
  locationId?: string;
  allocationType?: DeskAllocationType;
  search?: string;
  page: number;
  pageSize?: number;
  refreshKey?: number;
}

export function useAdminDesksQuery({
  enabled,
  locationId,
  allocationType,
  search,
  page,
  pageSize = ADMIN_TABLE_PAGE_SIZE,
  refreshKey = 0,
}: UseAdminDesksQueryParams): AsyncQueryState<PaginatedResponse<Desk>> {
  const [data, setData] = useState<PaginatedResponse<Desk> | null>(null);
  const [isLoading, setIsLoading] = useState<boolean>(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!enabled) {
      setIsLoading(false);
      return;
    }

    const controller = new AbortController();
    const { signal } = controller;

    const run = async () => {
      setIsLoading(true);
      setError(null);
      try {
        const token = await getCurrentIdToken();
        if (!token || signal.aborted) {
          return;
        }

        const safePage = Math.max(1, page);
        const result = await fetchDesksPage(
          {
            locationId: locationId && locationId !== 'all' ? locationId : undefined,
            allocationType,
            search: search?.trim() || undefined,
            limit: pageSize,
            offset: (safePage - 1) * pageSize,
          },
          { signal }
        );

        if (!signal.aborted) {
          setData(result);
        }
      } catch (err) {
        if (signal.aborted || isAbortError(err)) {
          return;
        }
        setError(toErrorMessage(err, 'Unable to load desk inventory from booking-api.'));
      } finally {
        if (!signal.aborted) {
          setIsLoading(false);
        }
      }
    };

    void run();
    return () => {
      controller.abort();
    };
  }, [enabled, locationId, allocationType, search, page, pageSize, refreshKey]);

  return { data, isLoading, error };
}

export interface UseDailyOccupancyReportParams {
  enabled: boolean;
  locationId?: string;
  startDate: string;
  endDate: string;
}

export function useDailyOccupancyReport({
  enabled,
  locationId,
  startDate,
  endDate,
}: UseDailyOccupancyReportParams): AsyncQueryState<DailyOccupancyReportResponse> {
  const [data, setData] = useState<DailyOccupancyReportResponse | null>(null);
  const [isLoading, setIsLoading] = useState<boolean>(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!enabled || !startDate || !endDate || startDate > endDate) {
      setIsLoading(false);
      return;
    }

    const controller = new AbortController();
    const { signal } = controller;

    const run = async () => {
      setIsLoading(true);
      setError(null);
      try {
        const token = await getCurrentIdToken();
        if (!token || signal.aborted) {
          return;
        }

        const result = await fetchDailyOccupancyReport(
          {
            startDate,
            endDate,
            locationId: locationId && locationId !== 'all' ? locationId : undefined,
          },
          { signal }
        );

        if (!signal.aborted) {
          setData(result);
        }
      } catch (err) {
        if (signal.aborted || isAbortError(err)) {
          return;
        }
        setError(toErrorMessage(err, 'Unable to load occupancy report from booking-api.'));
      } finally {
        if (!signal.aborted) {
          setIsLoading(false);
        }
      }
    };

    void run();
    return () => {
      controller.abort();
    };
  }, [enabled, locationId, startDate, endDate]);

  return { data, isLoading, error };
}
