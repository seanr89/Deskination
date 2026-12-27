import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { EditableFloorPlan } from '../EditableFloorPlan';
import { useAdminWorkspaceActions } from '../../hooks/useAdminWorkspaceActions';
import * as DeskBookingContext from '../../context/DeskBookingContext';
import {
  batchUpdateDeskPositionsApi,
  createDeskApi,
  deleteDeskApi,
  updateDeskApi,
  updateFloorElementsApi,
} from '../../services/apiClient';
import type { Booking, Desk, Floor, FloorElement, Location, SlotType, UserDirectoryItem } from '../../types/deskBooking';

let stateCells: unknown[] = [];
let stateCursor = 0;
let refCells: { current: unknown }[] = [];
let refCursor = 0;

function resetHookState() {
  stateCells = [];
  stateCursor = 0;
  refCells = [];
  refCursor = 0;
}

vi.mock('react', async importOriginal => {
  const actual = await importOriginal<typeof import('react')>();
  return {
    ...actual,
    useState: <T,>(initial: T | (() => T)) => {
      const idx = stateCursor++;
      if (idx >= stateCells.length) {
        stateCells.push(
          typeof initial === 'function' ? (initial as () => T)() : initial
        );
      }
      const setState = (updater: T | ((prev: T) => T)) => {
        const current = stateCells[idx] as T;
        stateCells[idx] =
          typeof updater === 'function'
            ? (updater as (prev: T) => T)(current)
            : updater;
      };
      return [stateCells[idx] as T, setState] as const;
    },
    useRef: <T,>(initial: T) => {
      const idx = refCursor++;
      if (idx >= refCells.length) {
        refCells.push({ current: initial });
      }
      return refCells[idx] as React.MutableRefObject<T>;
    },
    useEffect: () => {},
    useCallback: <T extends (...args: never[]) => unknown>(fn: T) => fn,
  };
});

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

vi.mock('../../services/apiClient', async importOriginal => {
  const actual = await importOriginal<typeof import('../../services/apiClient')>();
  return {
    ...actual,
    batchUpdateDeskPositionsApi: vi.fn(async () => []),
    createDeskApi: vi.fn(async (d: Desk) => d),
    updateDeskApi: vi.fn(async (d: Desk) => d),
    deleteDeskApi: vi.fn(async () => {}),
    updateFloorElementsApi: vi.fn(async (_loc: string, _flr: string, elements: FloorElement[]) => ({
      id: _flr,
      locationId: _loc,
      name: 'Level 4',
      level: 4,
      zones: [],
      elements,
    })),
  };
});

function makeDesk(overrides: Partial<Desk> = {}): Desk {
  return {
    id: 'desk-1',
    code: 'LDN-401',
    name: 'Desk 401',
    locationId: 'loc-london',
    floorId: 'flr-ldn-4',
    zoneId: 'zn-ldn-focus',
    deskType: 'standing',
    equipment: ['Monitor'],
    status: 'active',
    position: { x: 20, y: 30 },
    rotation: 0,
    ...overrides,
  };
}

function makeFloor(elements: FloorElement[] = []): Floor {
  return {
    id: 'flr-ldn-4',
    locationId: 'loc-london',
    name: 'Level 4 - Engineering',
    level: 4,
    zones: [
      {
        id: 'zn-ldn-focus',
        floorId: 'flr-ldn-4',
        name: 'Focus Zone',
        code: 'FOCUS',
        description: 'Quiet area',
      },
    ],
    elements,
  };
}

function extractText(node: React.ReactNode): string {
  if (node == null || typeof node === 'boolean') return '';
  if (typeof node === 'string' || typeof node === 'number') return String(node);
  if (Array.isArray(node)) return node.map(extractText).join('');
  if (React.isValidElement<{ children?: React.ReactNode }>(node)) {
    return extractText(node.props.children);
  }
  return '';
}

function findElements(
  node: React.ReactNode,
  predicate: (el: React.ReactElement<Record<string, unknown>>) => boolean,
  acc: React.ReactElement<Record<string, unknown>>[] = []
): React.ReactElement<Record<string, unknown>>[] {
  if (node == null || typeof node === 'boolean' || typeof node === 'string' || typeof node === 'number') {
    return acc;
  }
  if (Array.isArray(node)) {
    for (const child of node) {
      findElements(child, predicate, acc);
    }
    return acc;
  }
  if (React.isValidElement<Record<string, unknown>>(node)) {
    if (predicate(node)) {
      acc.push(node);
    }
    if (node.props.children !== undefined) {
      findElements(node.props.children as React.ReactNode, predicate, acc);
    }
  }
  return acc;
}

function renderEditableFloorPlan(props: React.ComponentProps<typeof EditableFloorPlan>) {
  stateCursor = 0;
  refCursor = 0;
  return EditableFloorPlan(props) as React.ReactElement<Record<string, unknown>>;
}

function findButtonByText(tree: React.ReactNode, textIncludes: string) {
  const matches = findElements(
    tree,
    el => el.type === 'button' && extractText(el).includes(textIncludes)
  );
  expect(matches.length).toBeGreaterThan(0);
  return matches[0];
}

describe('EditableFloorPlan save diffing', () => {
  const saveFloorLayoutMock = vi.fn<
    (params: DeskBookingContext.SaveFloorLayoutParams) => Promise<boolean>
  >(async () => true);

  beforeEach(() => {
    vi.clearAllMocks();
    resetHookState();
    saveFloorLayoutMock.mockResolvedValue(true);
    vi.mocked(DeskBookingContext.useDeskBooking).mockReturnValue({
      saveFloorLayout: saveFloorLayoutMock,
    } as unknown as DeskBookingContext.DeskBookingContextType);
  });

  it('performs zero write requests when saving with no changes', async () => {
    const floor = makeFloor([
      { id: 'el-1', name: 'Room A', type: 'room', x: 80, y: 10, width: 15, height: 20, label: 'Room A' },
    ]);
    const desks = [
      makeDesk({ id: 'd1', code: 'LDN-401' }),
      makeDesk({ id: 'd2', code: 'LDN-402', position: { x: 40, y: 30 } }),
    ];

    const tree = renderEditableFloorPlan({ floor, desks, onClose: vi.fn() });
    const saveBtn = findButtonByText(tree, 'Save Layout');
    await (saveBtn.props.onClick as () => Promise<void>)();

    expect(saveFloorLayoutMock).not.toHaveBeenCalled();
  });

  it('sends only moved/rotated desks in positionUpdates with zero metadata updates, and zero calls on repeat save', async () => {
    const floor = makeFloor([
      { id: 'el-1', name: 'Room A', type: 'room', x: 80, y: 10, width: 15, height: 20, label: 'Room A' },
    ]);
    const desks = [
      makeDesk({ id: 'd1', code: 'LDN-401', rotation: 0 }),
      makeDesk({ id: 'd2', code: 'LDN-402', position: { x: 40, y: 30 }, rotation: 0 }),
      makeDesk({ id: 'd3', code: 'LDN-403', position: { x: 60, y: 30 }, rotation: 0 }),
    ];
    const props = { floor, desks, onClose: vi.fn(), onSaved: vi.fn() };

    // 1. Select desk d1 (rendered with code "401")
    let tree = renderEditableFloorPlan(props);
    const deskNode = findElements(
      tree,
      el => el.type === 'div' && typeof el.props.onMouseDown === 'function' && extractText(el).includes('401')
    )[0];
    expect(deskNode).toBeDefined();
    (deskNode.props.onMouseDown as (e: { stopPropagation: () => void }) => void)({
      stopPropagation: () => {},
    });

    // 2. Click Rotate button
    tree = renderEditableFloorPlan(props);
    const rotateBtn = findButtonByText(tree, 'Rotate');
    (rotateBtn.props.onClick as () => void)();

    // 3. Click Save Layout
    tree = renderEditableFloorPlan(props);
    const saveBtn = findButtonByText(tree, 'Save Layout');
    await (saveBtn.props.onClick as () => Promise<void>)();

    expect(saveFloorLayoutMock).toHaveBeenCalledTimes(1);
    expect(saveFloorLayoutMock).toHaveBeenCalledWith({
      locationId: 'loc-london',
      floorId: 'flr-ldn-4',
      positionUpdates: [{ id: 'd1', position: { x: 20, y: 30 }, rotation: 90 }],
      addedDesks: [],
      updatedDesks: [],
      deletedDeskIds: [],
      elements: undefined,
    });
    expect(props.onSaved).toHaveBeenCalledTimes(1);

    // 4. Clicking Save Layout again immediately sends zero requests
    saveFloorLayoutMock.mockClear();
    tree = renderEditableFloorPlan(props);
    const saveAgainBtn = findButtonByText(tree, 'Save Layout');
    await (saveAgainBtn.props.onClick as () => Promise<void>)();
    expect(saveFloorLayoutMock).not.toHaveBeenCalled();
  });

  it('partitions metadata edits, position edits, deletions, and element edits into disjoint sets', async () => {
    const floor = makeFloor([
      { id: 'el-1', name: 'Room A', type: 'room', x: 80, y: 10, width: 15, height: 20, label: 'Room A' },
    ]);
    const desks = [
      makeDesk({ id: 'd1', code: 'LDN-401', name: 'Desk 401', rotation: 0 }),
      makeDesk({ id: 'd2', code: 'LDN-402', name: 'Desk 402', position: { x: 40, y: 30 }, rotation: 0 }),
      makeDesk({ id: 'd3', code: 'LDN-403', name: 'Desk 403', position: { x: 60, y: 30 }, rotation: 0 }),
    ];
    const props = { floor, desks, onClose: vi.fn() };

    // Select d1, rotate AND rename it -> must go ONLY to updatedDesks (not positionUpdates)
    let tree = renderEditableFloorPlan(props);
    const d1Node = findElements(
      tree,
      el => el.type === 'div' && typeof el.props.onMouseDown === 'function' && extractText(el).includes('401')
    )[0];
    (d1Node.props.onMouseDown as (e: { stopPropagation: () => void }) => void)({ stopPropagation: () => {} });

    tree = renderEditableFloorPlan(props);
    (findButtonByText(tree, 'Rotate').props.onClick as () => void)();

    tree = renderEditableFloorPlan(props);
    const nameInput = findElements(
      tree,
      el => el.type === 'input' && el.props.value === 'Desk 401'
    )[0];
    (nameInput.props.onChange as (e: { target: { value: string } }) => void)({
      target: { value: 'Renamed Desk 401' },
    });

    // Select d2 and rotate ONLY -> must go ONLY to positionUpdates
    tree = renderEditableFloorPlan(props);
    const d2Node = findElements(
      tree,
      el => el.type === 'div' && typeof el.props.onMouseDown === 'function' && extractText(el).includes('402')
    )[0];
    (d2Node.props.onMouseDown as (e: { stopPropagation: () => void }) => void)({ stopPropagation: () => {} });

    tree = renderEditableFloorPlan(props);
    (findButtonByText(tree, 'Rotate').props.onClick as () => void)();

    // Select d3 and delete it -> must go ONLY to deletedDeskIds
    tree = renderEditableFloorPlan(props);
    const d3Node = findElements(
      tree,
      el => el.type === 'div' && typeof el.props.onMouseDown === 'function' && extractText(el).includes('403')
    )[0];
    (d3Node.props.onMouseDown as (e: { stopPropagation: () => void }) => void)({ stopPropagation: () => {} });

    tree = renderEditableFloorPlan(props);
    (findButtonByText(tree, 'Delete').props.onClick as () => void)();

    // Save layout
    tree = renderEditableFloorPlan(props);
    await (findButtonByText(tree, 'Save Layout').props.onClick as () => Promise<void>)();

    expect(saveFloorLayoutMock).toHaveBeenCalledTimes(1);
    const callArg = saveFloorLayoutMock.mock.calls[0][0];
    expect(callArg.positionUpdates).toEqual([
      { id: 'd2', position: { x: 40, y: 30 }, rotation: 90 },
    ]);
    expect(callArg.updatedDesks).toHaveLength(1);
    expect(callArg.updatedDesks[0].id).toBe('d1');
    expect(callArg.updatedDesks[0].name).toBe('Renamed Desk 401');
    expect(callArg.updatedDesks[0].rotation).toBe(90);
    expect(callArg.deletedDeskIds).toEqual(['d3']);
    expect(callArg.addedDesks).toEqual([]);
    expect(callArg.elements).toBeUndefined();
  });
});

describe('useAdminWorkspaceActions.saveFloorLayout', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    resetHookState();
  });

  function setupHook(initialDesks: Desk[], initialLocations: Location[], initialBookings: Booking[] = []) {
    let desksState = initialDesks;
    let locationsState = initialLocations;
    let bookingsState = initialBookings;
    const bumpDataVersion = vi.fn();

    const setDesks: React.Dispatch<React.SetStateAction<Desk[]>> = updater => {
      desksState = typeof updater === 'function' ? updater(desksState) : updater;
    };
    const setLocations: React.Dispatch<React.SetStateAction<Location[]>> = updater => {
      locationsState = typeof updater === 'function' ? updater(locationsState) : updater;
    };
    const setBookings: React.Dispatch<React.SetStateAction<Booking[]>> = updater => {
      bookingsState = typeof updater === 'function' ? updater(bookingsState) : updater;
    };

    const runAuthenticatedApi = async <T,>(
      action: () => Promise<T>,
      onError?: () => void
    ): Promise<T | null> => {
      try {
        return await action();
      } catch {
        onError?.();
        return null;
      }
    };

    const actions = useAdminWorkspaceActions({
      setUsers: vi.fn() as React.Dispatch<React.SetStateAction<UserDirectoryItem[]>>,
      locations: locationsState,
      setLocations,
      currentLocationId: 'loc-london',
      setCurrentLocationId: vi.fn(),
      currentFloorId: 'flr-ldn-4',
      setCurrentFloorId: vi.fn(),
      desks: desksState,
      setDesks,
      bookings: bookingsState,
      setBookings,
      setSelectedDate: vi.fn(),
      setSelectedSlot: vi.fn() as React.Dispatch<React.SetStateAction<SlotType>>,
      bumpDataVersion,
      runAuthenticatedApi,
    });

    return {
      actions,
      bumpDataVersion,
      getDesks: () => desksState,
      getLocations: () => locationsState,
      getBookings: () => bookingsState,
    };
  }

  it('calls only batchUpdateDeskPositionsApi and bumps dataVersion once for position-only saves', async () => {
    const d1 = makeDesk({ id: 'd1', position: { x: 10, y: 10 }, rotation: 0 });
    const d2 = makeDesk({ id: 'd2', position: { x: 20, y: 20 }, rotation: 0 });
    const loc: Location = {
      id: 'loc-london',
      name: 'London HQ',
      city: 'London',
      country: 'UK',
      address: '1 Main St',
      timezone: 'Europe/London',
      floors: [makeFloor()],
      advanceBookingDaysLimit: 30,
      openingHours: '08:00 - 19:00',
      description: 'HQ',
    };

    vi.mocked(batchUpdateDeskPositionsApi).mockResolvedValueOnce([
      { ...d1, position: { x: 45, y: 55 }, rotation: 90 },
    ]);

    const { actions, bumpDataVersion, getDesks } = setupHook([d1, d2], [loc]);

    const ok = await actions.saveFloorLayout({
      locationId: 'loc-london',
      floorId: 'flr-ldn-4',
      positionUpdates: [{ id: 'd1', position: { x: 45, y: 55 }, rotation: 90 }],
      addedDesks: [],
      updatedDesks: [],
      deletedDeskIds: [],
    });

    expect(ok).toBe(true);
    expect(batchUpdateDeskPositionsApi).toHaveBeenCalledTimes(1);
    expect(updateDeskApi).not.toHaveBeenCalled();
    expect(createDeskApi).not.toHaveBeenCalled();
    expect(deleteDeskApi).not.toHaveBeenCalled();
    expect(updateFloorElementsApi).not.toHaveBeenCalled();
    expect(bumpDataVersion).toHaveBeenCalledTimes(1);
    expect(getDesks().find(d => d.id === 'd1')?.position).toEqual({ x: 45, y: 55 });
  });

  it('bumps dataVersion exactly once for mixed layout saves and rolls back cleanly on failure', async () => {
    const d1 = makeDesk({ id: 'd1' });
    const d2 = makeDesk({ id: 'd2', code: 'LDN-402' });
    const d3 = makeDesk({ id: 'd3', code: 'LDN-403' });
    const added = makeDesk({ id: 'desk-custom-1', code: 'LDN-404' });
    const loc: Location = {
      id: 'loc-london',
      name: 'London HQ',
      city: 'London',
      country: 'UK',
      address: '1 Main St',
      timezone: 'Europe/London',
      floors: [makeFloor()],
      advanceBookingDaysLimit: 30,
      openingHours: '08:00 - 19:00',
      description: 'HQ',
    };

    const { actions, bumpDataVersion } = setupHook([d1, d2, d3], [loc]);

    const ok = await actions.saveFloorLayout({
      locationId: 'loc-london',
      floorId: 'flr-ldn-4',
      positionUpdates: [{ id: 'd1', position: { x: 80, y: 80 }, rotation: 90 }],
      addedDesks: [added],
      updatedDesks: [{ ...d2, name: 'Updated 402' }],
      deletedDeskIds: ['d3'],
      elements: [{ id: 'el-new', name: 'Pod', type: 'room', x: 50, y: 50, width: 10, height: 10 }],
    });

    expect(ok).toBe(true);
    expect(batchUpdateDeskPositionsApi).toHaveBeenCalledTimes(1);
    expect(createDeskApi).toHaveBeenCalledTimes(1);
    expect(updateDeskApi).toHaveBeenCalledTimes(1);
    expect(deleteDeskApi).toHaveBeenCalledTimes(1);
    expect(updateFloorElementsApi).toHaveBeenCalledTimes(1);
    expect(bumpDataVersion).toHaveBeenCalledTimes(1);

    // Failure case rolls back desks and does not bump dataVersion
    resetHookState();
    vi.clearAllMocks();
    vi.mocked(updateDeskApi).mockRejectedValueOnce(new Error('500 Server Error'));
    const failed = setupHook([d1, d2], [loc]);
    const okFail = await failed.actions.saveFloorLayout({
      locationId: 'loc-london',
      floorId: 'flr-ldn-4',
      positionUpdates: [],
      addedDesks: [],
      updatedDesks: [{ ...d2, name: 'Should Rollback' }],
      deletedDeskIds: [],
    });

    expect(okFail).toBe(false);
    expect(failed.bumpDataVersion).not.toHaveBeenCalled();
    expect(failed.getDesks().find(d => d.id === 'd2')?.name).toBe('Desk 401');
  });
});
