import { useCallback, useRef } from 'react';
import type React from 'react';
import type {
  Booking,
  Desk,
  DeskAllocationType,
  Floor,
  FloorElement,
  Location,
  SlotType,
  UserDirectoryItem,
} from '../types/deskBooking';
import type { SaveFloorLayoutParams } from '../context/deskBookingTypes';
import { getTodayIsoDate } from '../utils/dateUtils';
import {
  batchUpdateDeskPositionsApi,
  createDeskApi,
  createLocationApi,
  deleteDeskApi,
  deleteLocationApi,
  resetWorkspaceApi,
  updateDeskAllocationApi,
  updateDeskApi,
  updateDeskPositionApi,
  updateFloorElementsApi,
  updateLocationApi,
} from '../services/apiClient';

export interface UseAdminWorkspaceActionsParams {
  setUsers: React.Dispatch<React.SetStateAction<UserDirectoryItem[]>>;
  locations: Location[];
  setLocations: React.Dispatch<React.SetStateAction<Location[]>>;
  currentLocationId: string;
  setCurrentLocationId: React.Dispatch<React.SetStateAction<string>>;
  currentFloorId: string;
  setCurrentFloorId: React.Dispatch<React.SetStateAction<string>>;
  desks: Desk[];
  setDesks: React.Dispatch<React.SetStateAction<Desk[]>>;
  bookings: Booking[];
  setBookings: React.Dispatch<React.SetStateAction<Booking[]>>;
  setSelectedDate: React.Dispatch<React.SetStateAction<string>>;
  setSelectedSlot: React.Dispatch<React.SetStateAction<SlotType>>;
  bumpDataVersion: () => void;
  pruneLocationCache?: (locationId: string) => void;
  runAuthenticatedApi: <T>(action: () => Promise<T>, onError?: () => void) => Promise<T | null>;
}

export function useAdminWorkspaceActions({
  setUsers,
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
  setSelectedDate,
  setSelectedSlot,
  bumpDataVersion,
  pruneLocationCache,
  runAuthenticatedApi,
}: UseAdminWorkspaceActionsParams) {
  const locationsRef = useRef(locations);
  locationsRef.current = locations;

  const desksRef = useRef(desks);
  desksRef.current = desks;

  const bookingsRef = useRef(bookings);
  bookingsRef.current = bookings;

  const currentLocationIdRef = useRef(currentLocationId);
  currentLocationIdRef.current = currentLocationId;

  const currentFloorIdRef = useRef(currentFloorId);
  currentFloorIdRef.current = currentFloorId;

  const updateDeskAllocation = useCallback(
    (
      deskId: string,
      allocationType: DeskAllocationType,
      designatedUserId?: string,
      designatedUserName?: string,
      designatedDepartment?: string,
      requiresApproval?: boolean
    ) => {
      const previousDesk = desksRef.current.find(d => d.id === deskId);
      setDesks(prev =>
        prev.map(d =>
          d.id === deskId
            ? {
                ...d,
                allocationType,
                designatedUserId: allocationType === 'designated' ? designatedUserId : undefined,
                designatedUserName: allocationType === 'designated' ? designatedUserName : undefined,
                designatedDepartment:
                  allocationType === 'designated' ? designatedDepartment : undefined,
                requiresApproval:
                  allocationType === 'requires_approval' ? true : requiresApproval,
              }
            : d
        )
      );

      void runAuthenticatedApi(
        () =>
          updateDeskAllocationApi(deskId, {
            allocationType,
            designatedUserId,
            designatedUserName,
            designatedDepartment,
            requiresApproval,
          }),
        () => {
          if (previousDesk) {
            setDesks(prev => prev.map(d => (d.id === deskId ? previousDesk : d)));
          }
        }
      ).then(updated => {
        if (updated) {
          setDesks(prev => prev.map(d => (d.id === deskId ? updated : d)));
          bumpDataVersion();
        }
      });
    },
    [setDesks, runAuthenticatedApi, bumpDataVersion]
  );

  const addLocation = useCallback(
    (locData: Omit<Location, 'id'>): Location => {
      const newLoc: Location = {
        ...locData,
        id: `loc-${Date.now()}`,
      };
      setLocations(prev => [...prev, newLoc]);

      void runAuthenticatedApi(
        () => createLocationApi(newLoc),
        () => {
          setLocations(prev => prev.filter(l => l.id !== newLoc.id));
        }
      ).then(created => {
        if (created) {
          setLocations(prev => prev.map(l => (l.id === newLoc.id ? created : l)));
          bumpDataVersion();
        }
      });

      return newLoc;
    },
    [setLocations, runAuthenticatedApi, bumpDataVersion]
  );

  const updateLocation = useCallback(
    (updated: Location) => {
      const previousLocation = locationsRef.current.find(l => l.id === updated.id);
      setLocations(prev => prev.map(l => (l.id === updated.id ? updated : l)));

      void runAuthenticatedApi(
        () => updateLocationApi(updated),
        () => {
          if (previousLocation) {
            setLocations(prev => prev.map(l => (l.id === updated.id ? previousLocation : l)));
          }
        }
      ).then(saved => {
        if (saved) {
          setLocations(prev => prev.map(l => (l.id === saved.id ? saved : l)));
          bumpDataVersion();
        }
      });
    },
    [setLocations, runAuthenticatedApi, bumpDataVersion]
  );

  const deleteLocation = useCallback(
    (id: string) => {
      const previousLocations = locationsRef.current;
      const previousDesks = desksRef.current;
      const previousBookings = bookingsRef.current;
      const previousLocationId = currentLocationIdRef.current;
      const previousFloorId = currentFloorIdRef.current;

      setLocations(prev => prev.filter(l => l.id !== id));
      setDesks(prev => prev.filter(d => d.locationId !== id));
      setBookings(prev => prev.filter(b => b.locationId !== id));
      if (previousLocationId === id) {
        const remaining = previousLocations.filter(l => l.id !== id);
        if (remaining.length > 0) {
          setCurrentLocationId(remaining[0].id);
        }
      }

      void runAuthenticatedApi(
        () => deleteLocationApi(id),
        () => {
          setLocations(previousLocations);
          setDesks(previousDesks);
          setBookings(previousBookings);
          setCurrentLocationId(previousLocationId);
          setCurrentFloorId(previousFloorId);
        }
      ).then(res => {
        if (res !== null) {
          pruneLocationCache?.(id);
          bumpDataVersion();
        }
      });
    },
    [
      setLocations,
      setDesks,
      setBookings,
      setCurrentLocationId,
      setCurrentFloorId,
      runAuthenticatedApi,
      pruneLocationCache,
      bumpDataVersion,
    ]
  );

  const addDesk = useCallback(
    (deskData: Omit<Desk, 'id'>): Desk => {
      const newDesk: Desk = {
        ...deskData,
        id: `desk-${Date.now()}`,
      };
      setDesks(prev => [...prev, newDesk]);

      void runAuthenticatedApi(
        () => createDeskApi(newDesk),
        () => {
          setDesks(prev => prev.filter(d => d.id !== newDesk.id));
        }
      ).then(created => {
        if (created) {
          setDesks(prev => prev.map(d => (d.id === newDesk.id ? created : d)));
          bumpDataVersion();
        }
      });

      return newDesk;
    },
    [setDesks, runAuthenticatedApi, bumpDataVersion]
  );

  const updateDesk = useCallback(
    (updated: Desk) => {
      const previousDesk = desksRef.current.find(d => d.id === updated.id);
      setDesks(prev => prev.map(d => (d.id === updated.id ? updated : d)));

      void runAuthenticatedApi(
        () => updateDeskApi(updated),
        () => {
          if (previousDesk) {
            setDesks(prev => prev.map(d => (d.id === updated.id ? previousDesk : d)));
          }
        }
      ).then(saved => {
        if (saved) {
          setDesks(prev => prev.map(d => (d.id === saved.id ? saved : d)));
          bumpDataVersion();
        }
      });
    },
    [setDesks, runAuthenticatedApi, bumpDataVersion]
  );

  const deleteDesk = useCallback(
    (id: string) => {
      const previousDesks = desksRef.current;
      const previousBookings = bookingsRef.current;
      setDesks(prev => prev.filter(d => d.id !== id));
      setBookings(prev => prev.filter(b => b.deskId !== id));
      void runAuthenticatedApi(
        () => deleteDeskApi(id),
        () => {
          setDesks(previousDesks);
          setBookings(previousBookings);
        }
      ).then(res => {
        if (res !== null) {
          bumpDataVersion();
        }
      });
    },
    [setDesks, setBookings, runAuthenticatedApi, bumpDataVersion]
  );

  const updateDeskPosition = useCallback(
    (deskId: string, position: { x: number; y: number }, rotation?: number) => {
      const previousDesk = desksRef.current.find(d => d.id === deskId);
      setDesks(prev =>
        prev.map(d =>
          d.id === deskId
            ? {
                ...d,
                position,
                rotation: rotation !== undefined ? rotation : d.rotation,
              }
            : d
        )
      );

      void runAuthenticatedApi(
        () => updateDeskPositionApi(deskId, position, rotation),
        () => {
          if (previousDesk) {
            setDesks(prev => prev.map(d => (d.id === deskId ? previousDesk : d)));
          }
        }
      ).then(saved => {
        if (saved) {
          setDesks(prev => prev.map(d => (d.id === deskId ? saved : d)));
        }
      });
    },
    [setDesks, runAuthenticatedApi]
  );

  const batchUpdateDeskPositions = useCallback(
    (updates: { id: string; position: { x: number; y: number }; rotation?: number }[]) => {
      const previousDesks = desksRef.current;
      const updateMap = new Map(updates.map(u => [u.id, u]));
      setDesks(prev =>
        prev.map(d => {
          const match = updateMap.get(d.id);
          if (match) {
            return {
              ...d,
              position: match.position,
              rotation: match.rotation !== undefined ? match.rotation : d.rotation,
            };
          }
          return d;
        })
      );

      void runAuthenticatedApi(
        () => batchUpdateDeskPositionsApi(updates),
        () => {
          setDesks(previousDesks);
        }
      );
    },
    [setDesks, runAuthenticatedApi]
  );

  const updateFloorElements = useCallback(
    (locationId: string, floorId: string, elements: FloorElement[]) => {
      const previousLocations = locationsRef.current;
      setLocations(prev =>
        prev.map(loc =>
          loc.id === locationId
            ? {
                ...loc,
                floors: loc.floors.map(fl =>
                  fl.id === floorId ? { ...fl, elements } : fl
                ),
              }
            : loc
        )
      );

      void runAuthenticatedApi(
        () => updateFloorElementsApi(locationId, floorId, elements),
        () => {
          setLocations(previousLocations);
        }
      );
    },
    [setLocations, runAuthenticatedApi]
  );

  const saveFloorLayout = useCallback(
    async ({
      locationId,
      floorId,
      positionUpdates,
      addedDesks,
      updatedDesks,
      deletedDeskIds,
      elements,
    }: SaveFloorLayoutParams): Promise<boolean> => {
      if (
        positionUpdates.length === 0 &&
        addedDesks.length === 0 &&
        updatedDesks.length === 0 &&
        deletedDeskIds.length === 0 &&
        elements === undefined
      ) {
        return true;
      }

      const previousDesks = desksRef.current;
      const previousBookings = bookingsRef.current;
      const previousLocations = locationsRef.current;

      const deletedIdSet = new Set(deletedDeskIds);
      const positionMap = new Map(positionUpdates.map(u => [u.id, u]));
      const updatedDeskMap = new Map(updatedDesks.map(d => [d.id, d]));

      if (
        positionUpdates.length > 0 ||
        addedDesks.length > 0 ||
        updatedDesks.length > 0 ||
        deletedDeskIds.length > 0
      ) {
        setDesks(prev => {
          const next = prev
            .filter(d => !deletedIdSet.has(d.id))
            .map(d => {
              const meta = updatedDeskMap.get(d.id);
              if (meta) return meta;
              const pos = positionMap.get(d.id);
              if (pos) {
                return {
                  ...d,
                  position: pos.position,
                  rotation: pos.rotation !== undefined ? pos.rotation : d.rotation,
                };
              }
              return d;
            });
          return addedDesks.length > 0 ? [...next, ...addedDesks] : next;
        });
      }

      if (deletedDeskIds.length > 0) {
        setBookings(prev => prev.filter(b => !deletedIdSet.has(b.deskId)));
      }

      if (elements !== undefined) {
        setLocations(prev =>
          prev.map(loc =>
            loc.id === locationId
              ? {
                  ...loc,
                  floors: loc.floors.map(fl =>
                    fl.id === floorId ? { ...fl, elements } : fl
                  ),
                }
              : loc
          )
        );
      }

      const result = await runAuthenticatedApi(
        async () => {
          const [positionResults, createdResults, updatedResults, , updatedFloor] =
            await Promise.all([
              positionUpdates.length > 0
                ? batchUpdateDeskPositionsApi(positionUpdates)
                : Promise.resolve<Desk[]>([]),
              addedDesks.length > 0
                ? Promise.all(
                    addedDesks.map(d =>
                      createDeskApi(d).then(saved => ({ clientId: d.id, saved }))
                    )
                  )
                : Promise.resolve<{ clientId: string; saved: Desk }[]>([]),
              updatedDesks.length > 0
                ? Promise.all(updatedDesks.map(d => updateDeskApi(d)))
                : Promise.resolve<Desk[]>([]),
              deletedDeskIds.length > 0
                ? Promise.all(deletedDeskIds.map(id => deleteDeskApi(id)))
                : Promise.resolve<void[]>([]),
              elements !== undefined
                ? updateFloorElementsApi(locationId, floorId, elements)
                : Promise.resolve<Floor | null>(null),
            ]);

          return { positionResults, createdResults, updatedResults, updatedFloor };
        },
        () => {
          setDesks(previousDesks);
          setBookings(previousBookings);
          setLocations(previousLocations);
        }
      );

      if (!result) {
        return false;
      }

      const savedById = new Map<string, Desk>();
      for (const d of result.positionResults ?? []) {
        savedById.set(d.id, d);
      }
      for (const d of result.updatedResults ?? []) {
        savedById.set(d.id, d);
      }
      const createdByClientId = new Map<string, Desk>();
      for (const entry of result.createdResults ?? []) {
        createdByClientId.set(entry.clientId, entry.saved);
      }

      if (savedById.size > 0 || createdByClientId.size > 0) {
        setDesks(prev =>
          prev.map(d => createdByClientId.get(d.id) ?? savedById.get(d.id) ?? d)
        );
      }

      if (result.updatedFloor) {
        const savedFloor = result.updatedFloor;
        setLocations(prev =>
          prev.map(loc =>
            loc.id === locationId
              ? {
                  ...loc,
                  floors: loc.floors.map(fl => (fl.id === floorId ? savedFloor : fl)),
                }
              : loc
          )
        );
      }

      bumpDataVersion();
      return true;
    },
    [setDesks, setBookings, setLocations, runAuthenticatedApi, bumpDataVersion]
  );

  const resetToDefaults = useCallback(() => {
    setSelectedDate(getTodayIsoDate());
    setSelectedSlot('full_day');

    void runAuthenticatedApi(() => resetWorkspaceApi()).then(snapshot => {
      if (snapshot) {
        setUsers(snapshot.users);
        setLocations(snapshot.locations);
        setDesks(snapshot.desks);
        setBookings(snapshot.bookings);
        bumpDataVersion();
        if (snapshot.locations.length > 0) {
          setCurrentLocationId(snapshot.locations[0].id);
          setCurrentFloorId(snapshot.locations[0].floors[0]?.id || '');
        }
      }
    });
  }, [
    setSelectedDate,
    setSelectedSlot,
    runAuthenticatedApi,
    setUsers,
    setLocations,
    setDesks,
    setBookings,
    bumpDataVersion,
    setCurrentLocationId,
    setCurrentFloorId,
  ]);

  return {
    updateDeskAllocation,
    addLocation,
    updateLocation,
    deleteLocation,
    addDesk,
    updateDesk,
    deleteDesk,
    updateDeskPosition,
    batchUpdateDeskPositions,
    updateFloorElements,
    saveFloorLayout,
    resetToDefaults,
  };
}
