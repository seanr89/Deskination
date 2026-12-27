import React, { createContext, useContext, useMemo } from 'react';
import {
  type BookingActionResult,
  type DeskBookingContextType,
  type DeskBookingProviderProps,
  type LocationOccupancy,
  type SaveFloorLayoutParams,
  type WorkspaceActionsContextType,
  type WorkspaceAnalyticsContextType,
  type WorkspaceDataContextType,
  type WorkspaceSelectionContextType,
} from './deskBookingTypes';
import { useWorkspaceData } from '../hooks/useWorkspaceData';
import { useWorkspaceAnalytics } from '../hooks/useWorkspaceAnalytics';
import { useBookingActions } from '../hooks/useBookingActions';
import { useAdminWorkspaceActions } from '../hooks/useAdminWorkspaceActions';

export type {
  BookingActionResult,
  DeskBookingContextType,
  DeskBookingProviderProps,
  LocationOccupancy,
  SaveFloorLayoutParams,
  WorkspaceActionsContextType,
  WorkspaceAnalyticsContextType,
  WorkspaceDataContextType,
  WorkspaceSelectionContextType,
};

const WorkspaceSelectionContext = createContext<WorkspaceSelectionContextType | undefined>(
  undefined
);
const WorkspaceDataContext = createContext<WorkspaceDataContextType | undefined>(undefined);
const WorkspaceAnalyticsContext = createContext<WorkspaceAnalyticsContextType | undefined>(
  undefined
);
const WorkspaceActionsContext = createContext<WorkspaceActionsContextType | undefined>(undefined);
const DeskBookingContext = createContext<DeskBookingContextType | undefined>(undefined);

export const DeskBookingProvider: React.FC<DeskBookingProviderProps> = ({
  children,
  ...initialProps
}) => {
  const data = useWorkspaceData(initialProps);

  const analytics = useWorkspaceAnalytics({
    currentLocationId: data.currentLocationId,
    locations: data.locations,
    selectedDate: data.selectedDate,
    currentUserId: data.currentUser.id,
    dataVersion: data.dataVersion,
  });

  const bookingActions = useBookingActions({
    bookings: data.bookings,
    setBookings: data.setBookings,
    currentUser: data.currentUser,
    setApiError: data.setApiError,
    bumpDataVersion: data.bumpDataVersion,
    invalidateBookingAnalytics: analytics.invalidateBookingAnalytics,
    runAuthenticatedApi: data.runAuthenticatedApi,
  });

  const adminActions = useAdminWorkspaceActions({
    setUsers: data.setUsers,
    locations: data.locations,
    setLocations: data.setLocations,
    currentLocationId: data.currentLocationId,
    setCurrentLocationId: data.setCurrentLocationId,
    currentFloorId: data.currentFloorId,
    setCurrentFloorId: data.setCurrentFloorId,
    desks: data.desks,
    setDesks: data.setDesks,
    bookings: data.bookings,
    setBookings: data.setBookings,
    setSelectedDate: data.setSelectedDate,
    setSelectedSlot: data.setSelectedSlot,
    bumpDataVersion: data.bumpDataVersion,
    pruneLocationCache: analytics.pruneLocationCache,
    runAuthenticatedApi: data.runAuthenticatedApi,
  });

  const selectionValue = useMemo<WorkspaceSelectionContextType>(
    () => ({
      currentLocationId: data.currentLocationId,
      setCurrentLocationId: data.setCurrentLocationId,
      currentFloorId: data.currentFloorId,
      setCurrentFloorId: data.setCurrentFloorId,
      selectedDate: data.selectedDate,
      setSelectedDate: data.setSelectedDate,
      selectedSlot: data.selectedSlot,
      setSelectedSlot: data.setSelectedSlot,
    }),
    [
      data.currentLocationId,
      data.setCurrentLocationId,
      data.currentFloorId,
      data.setCurrentFloorId,
      data.selectedDate,
      data.setSelectedDate,
      data.selectedSlot,
      data.setSelectedSlot,
    ]
  );

  const dataValue = useMemo<WorkspaceDataContextType>(
    () => ({
      users: data.users,
      currentUser: data.currentUser,
      locations: data.locations,
      desks: data.desks,
      bookings: data.bookings,
      isHydrating: data.isHydrating,
      bookingsTotalCount: data.bookingsTotalCount,
      bookingsHasMore: data.bookingsHasMore,
      isLoadingMoreBookings: data.isLoadingMoreBookings,
      apiError: data.apiError,
    }),
    [
      data.users,
      data.currentUser,
      data.locations,
      data.desks,
      data.bookings,
      data.isHydrating,
      data.bookingsTotalCount,
      data.bookingsHasMore,
      data.isLoadingMoreBookings,
      data.apiError,
    ]
  );

  const analyticsValue = useMemo<WorkspaceAnalyticsContextType>(
    () => ({
      getUserStats: analytics.getUserStats,
      getDeskAvailability: analytics.getDeskAvailability,
      getLocationOccupancy: analytics.getLocationOccupancy,
      getColleaguesInOfficeToday: analytics.getColleaguesInOfficeToday,
      ensureUserStats: analytics.ensureUserStats,
      ensureDateAvailability: analytics.ensureDateAvailability,
      ensureColleagues: analytics.ensureColleagues,
    }),
    [
      analytics.getUserStats,
      analytics.getDeskAvailability,
      analytics.getLocationOccupancy,
      analytics.getColleaguesInOfficeToday,
      analytics.ensureUserStats,
      analytics.ensureDateAvailability,
      analytics.ensureColleagues,
    ]
  );

  const actionsValue = useMemo<WorkspaceActionsContextType>(
    () => ({
      setCurrentUser: data.setCurrentUser,
      upsertUser: data.upsertUser,
      ensureUsersLoaded: data.ensureUsersLoaded,
      ensureFloorLoaded: data.ensureFloorLoaded,
      bookDesk: bookingActions.bookDesk,
      requestDeskBooking: bookingActions.requestDeskBooking,
      cancelBooking: bookingActions.cancelBooking,
      checkInBooking: bookingActions.checkInBooking,
      approveBookingRequest: bookingActions.approveBookingRequest,
      rejectBookingRequest: bookingActions.rejectBookingRequest,
      updateDeskAllocation: adminActions.updateDeskAllocation,
      addLocation: adminActions.addLocation,
      updateLocation: adminActions.updateLocation,
      deleteLocation: adminActions.deleteLocation,
      addDesk: adminActions.addDesk,
      updateDesk: adminActions.updateDesk,
      deleteDesk: adminActions.deleteDesk,
      updateDeskPosition: adminActions.updateDeskPosition,
      batchUpdateDeskPositions: adminActions.batchUpdateDeskPositions,
      updateFloorElements: adminActions.updateFloorElements,
      saveFloorLayout: adminActions.saveFloorLayout,
      loadMoreBookings: data.loadMoreBookings,
      clearApiError: data.clearApiError,
      refreshWorkspace: data.hydrateFromBackend,
      resetToDefaults: adminActions.resetToDefaults,
    }),
    [
      data.setCurrentUser,
      data.upsertUser,
      data.ensureUsersLoaded,
      data.ensureFloorLoaded,
      data.loadMoreBookings,
      data.clearApiError,
      data.hydrateFromBackend,
      bookingActions.bookDesk,
      bookingActions.requestDeskBooking,
      bookingActions.cancelBooking,
      bookingActions.checkInBooking,
      bookingActions.approveBookingRequest,
      bookingActions.rejectBookingRequest,
      adminActions.updateDeskAllocation,
      adminActions.addLocation,
      adminActions.updateLocation,
      adminActions.deleteLocation,
      adminActions.addDesk,
      adminActions.updateDesk,
      adminActions.deleteDesk,
      adminActions.updateDeskPosition,
      adminActions.batchUpdateDeskPositions,
      adminActions.updateFloorElements,
      adminActions.saveFloorLayout,
      adminActions.resetToDefaults,
    ]
  );

  const combinedValue = useMemo<DeskBookingContextType>(
    () => ({
      ...selectionValue,
      ...dataValue,
      ...analyticsValue,
      ...actionsValue,
    }),
    [selectionValue, dataValue, analyticsValue, actionsValue]
  );

  return (
    <WorkspaceActionsContext.Provider value={actionsValue}>
      <WorkspaceDataContext.Provider value={dataValue}>
        <WorkspaceSelectionContext.Provider value={selectionValue}>
          <WorkspaceAnalyticsContext.Provider value={analyticsValue}>
            <DeskBookingContext.Provider value={combinedValue}>
              {children}
            </DeskBookingContext.Provider>
          </WorkspaceAnalyticsContext.Provider>
        </WorkspaceSelectionContext.Provider>
      </WorkspaceDataContext.Provider>
    </WorkspaceActionsContext.Provider>
  );
};

export const useWorkspaceSelection = (): WorkspaceSelectionContextType => {
  const context = useContext(WorkspaceSelectionContext);
  if (!context) {
    throw new Error('useWorkspaceSelection must be used within a DeskBookingProvider');
  }
  return context;
};

export const useWorkspaceDataContext = (): WorkspaceDataContextType => {
  const context = useContext(WorkspaceDataContext);
  if (!context) {
    throw new Error('useWorkspaceDataContext must be used within a DeskBookingProvider');
  }
  return context;
};

export const useWorkspaceAnalyticsContext = (): WorkspaceAnalyticsContextType => {
  const context = useContext(WorkspaceAnalyticsContext);
  if (!context) {
    throw new Error('useWorkspaceAnalyticsContext must be used within a DeskBookingProvider');
  }
  return context;
};

export const useWorkspaceActions = (): WorkspaceActionsContextType => {
  const context = useContext(WorkspaceActionsContext);
  if (!context) {
    throw new Error('useWorkspaceActions must be used within a DeskBookingProvider');
  }
  return context;
};

export const useDeskBooking = (): DeskBookingContextType => {
  const context = useContext(DeskBookingContext);
  if (!context) {
    throw new Error('useDeskBooking must be used within a DeskBookingProvider');
  }
  return context;
};
