import React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Header, type WorkspaceView } from '../Header';
import * as DeskBookingContext from '../../context/DeskBookingContext';
import * as AuthHook from '../../hooks/useAuth';
import type { User } from '../../types/deskBooking';

type EffectEntry = {
  deps: unknown[] | undefined;
  cleanup: (() => void) | void;
};

let stateCells: unknown[] = [];
let stateCursor = 0;
let refCells: { current: unknown }[] = [];
let refCursor = 0;
let effectCells: EffectEntry[] = [];
let effectCursor = 0;
let pendingEffects: Array<{ idx: number; fn: () => void | (() => void); deps: unknown[] | undefined }> = [];
let idCounter = 0;

function resetHookState() {
  for (const entry of effectCells) {
    if (typeof entry.cleanup === 'function') {
      entry.cleanup();
    }
  }
  stateCells = [];
  stateCursor = 0;
  refCells = [];
  refCursor = 0;
  effectCells = [];
  effectCursor = 0;
  pendingEffects = [];
  idCounter = 0;
}

function depsEqual(prev: unknown[] | undefined, next: unknown[] | undefined): boolean {
  if (!prev || !next || prev.length !== next.length) return false;
  return prev.every((item, idx) => Object.is(item, next[idx]));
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
    useEffect: (fn: () => void | (() => void), deps?: unknown[]) => {
      const idx = effectCursor++;
      const prev = effectCells[idx];
      if (!prev || !depsEqual(prev.deps, deps)) {
        pendingEffects.push({ idx, fn, deps });
      }
    },
    useCallback: <T extends (...args: never[]) => unknown>(fn: T) => fn,
    useId: () => {
      if (idCounter === 0) {
        idCounter = 1;
      }
      return 'header-test-id';
    },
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

vi.mock('../../hooks/useAuth', () => ({
  useAuth: vi.fn(),
}));

const employeeUser: User = {
  id: 'usr-emp-1',
  name: 'Alex Morgan',
  email: 'alex.morgan@deskination.io',
  role: 'employee',
  department: 'Engineering',
  jobTitle: 'Senior Software Engineer',
  avatarColor: 'bg-indigo-600',
};

const managerUser: User = {
  id: 'usr-mgr-1',
  name: 'Priya Patel',
  email: 'priya.patel@deskination.io',
  role: 'manager',
  department: 'Core Infrastructure',
  jobTitle: 'Engineering Manager',
  avatarColor: 'bg-teal-600',
};

const adminUser: User = {
  id: 'usr-admin-1',
  name: 'Elena Rostova',
  email: 'elena.rostova@deskination.io',
  role: 'admin',
  department: 'Workplace Operations',
  jobTitle: 'Director of Workplace',
  avatarColor: 'bg-blue-700',
};

const ownerUser: User = {
  id: 'usr-owner-sean',
  name: 'Sean Rafferty',
  email: 'srafferty89@gmail.com',
  role: 'owner',
  department: 'Platform & Executive Leadership',
  jobTitle: 'Platform Owner',
  avatarColor: 'bg-slate-900',
};

function createDeskContextMock(
  overrides: Partial<ReturnType<typeof DeskBookingContext.useDeskBooking>> = {}
) {
  return {
    users: [employeeUser],
    currentUser: employeeUser,
    setCurrentUser: vi.fn(),
    upsertUser: vi.fn(),
    locations: [],
    currentLocationId: '',
    setCurrentLocationId: vi.fn(),
    currentFloorId: '',
    setCurrentFloorId: vi.fn(),
    desks: [],
    bookings: [],
    selectedDate: '2026-11-15',
    setSelectedDate: vi.fn(),
    selectedSlot: 'full_day' as const,
    setSelectedSlot: vi.fn(),
    bookDesk: vi.fn(),
    requestDeskBooking: vi.fn(),
    cancelBooking: vi.fn(),
    checkInBooking: vi.fn(),
    approveBookingRequest: vi.fn(),
    rejectBookingRequest: vi.fn(),
    updateDeskAllocation: vi.fn(),
    addLocation: vi.fn(),
    updateLocation: vi.fn(),
    deleteLocation: vi.fn(),
    addDesk: vi.fn(),
    updateDesk: vi.fn(),
    deleteDesk: vi.fn(),
    updateDeskPosition: vi.fn(),
    batchUpdateDeskPositions: vi.fn(),
    updateFloorElements: vi.fn(),
    saveFloorLayout: vi.fn(async () => true),
    getUserStats: vi.fn(),
    getDeskAvailability: vi.fn(),
    getLocationOccupancy: vi.fn(),
    getColleaguesInOfficeToday: vi.fn(() => []),
    ensureUsersLoaded: vi.fn(async () => {}),
    ensureFloorLoaded: vi.fn(async () => {}),
    ensureUserStats: vi.fn(),
    ensureDateAvailability: vi.fn(),
    ensureColleagues: vi.fn(),
    isHydrating: false,
    bookingsTotalCount: 0,
    bookingsHasMore: false,
    isLoadingMoreBookings: false,
    loadMoreBookings: vi.fn(async () => {}),
    apiError: null,
    clearApiError: vi.fn(),
    refreshWorkspace: vi.fn(async () => {}),
    resetToDefaults: vi.fn(),
    ...overrides,
  };
}

function createAuthMock(
  overrides: Partial<ReturnType<typeof AuthHook.useAuth>> = {}
) {
  return {
    firebaseUser: null,
    workspaceUser: employeeUser,
    idToken: null,
    tokenResult: null,
    isLoading: false,
    isAuthenticated: true,
    isFirebaseConfigured: true,
    authMode: 'firebase' as const,
    error: null,
    signIn: vi.fn(),
    signUp: vi.fn(),
    signOut: vi.fn(async () => {}),
    sendPasswordReset: vi.fn(),
    updatePassword: vi.fn(),
    refreshIdToken: vi.fn(async () => null),
    saveRuntimeConfig: vi.fn(() => true),
    clearRuntimeConfig: vi.fn(),
    clearError: vi.fn(),
    ...overrides,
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
  if (
    node == null ||
    typeof node === 'boolean' ||
    typeof node === 'string' ||
    typeof node === 'number'
  ) {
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

type FocusableStub = {
  focus: ReturnType<typeof vi.fn<() => void>>;
};

type DocumentStub = {
  activeElement: unknown;
  addEventListener: ReturnType<typeof vi.fn>;
  removeEventListener: ReturnType<typeof vi.fn>;
  dispatch: (type: string, event: Record<string, unknown>) => void;
  listeners: Map<string, Set<(event: Record<string, unknown>) => void>>;
};

function createDocumentStub(): DocumentStub {
  const listeners = new Map<string, Set<(event: Record<string, unknown>) => void>>();
  return {
    activeElement: null,
    listeners,
    addEventListener: vi.fn((type: string, cb: (event: Record<string, unknown>) => void) => {
      let set = listeners.get(type);
      if (!set) {
        set = new Set();
        listeners.set(type, set);
      }
      set.add(cb);
    }),
    removeEventListener: vi.fn((type: string, cb: (event: Record<string, unknown>) => void) => {
      listeners.get(type)?.delete(cb);
    }),
    dispatch: (type: string, event: Record<string, unknown>) => {
      const set = listeners.get(type);
      if (!set) return;
      for (const cb of [...set]) {
        cb(event);
      }
    },
  };
}

function attachRefs(
  tree: React.ReactElement,
  nodeMap: {
    container: { contains: (target: unknown) => boolean };
    trigger: FocusableStub;
    menuItems: FocusableStub[];
  }
) {
  const containers = findElements(
    tree,
    el => el.type === 'div' && typeof el.props.className === 'string' && el.props.className === 'relative'
  );
  const refOf = (el: React.ReactElement) =>
    (el.props as { ref?: ((node: unknown) => void) | { current: unknown } }).ref;

  const triggerEl = findElements(tree, el => el.type === 'button' && el.props['aria-haspopup'] === 'menu')[0];
  if (triggerEl) {
    const ref = refOf(triggerEl);
    if (typeof ref === 'function') ref(nodeMap.trigger);
    else if (ref && 'current' in ref) ref.current = nodeMap.trigger;
  }

  const containerEl = containers[0];
  if (containerEl) {
    const ref = refOf(containerEl);
    if (typeof ref === 'function') ref(nodeMap.container);
    else if (ref && 'current' in ref) ref.current = nodeMap.container;
  }

  const itemEls = findElements(tree, el => el.type === 'button' && el.props.role === 'menuitem');
  itemEls.forEach((itemEl, idx) => {
    const ref = refOf(itemEl);
    if (!nodeMap.menuItems[idx]) {
      nodeMap.menuItems[idx] = { focus: vi.fn() };
    }
    if (typeof ref === 'function') ref(nodeMap.menuItems[idx]);
    else if (ref && 'current' in ref) ref.current = nodeMap.menuItems[idx];
  });
}

function flushEffects() {
  const toRun = pendingEffects;
  pendingEffects = [];
  for (const { idx, fn, deps } of toRun) {
    const prev = effectCells[idx];
    if (prev && typeof prev.cleanup === 'function') {
      prev.cleanup();
    }
    const cleanup = fn();
    effectCells[idx] = { deps, cleanup };
  }
}

function createHarness(initialView: WorkspaceView = 'book', onNavigate = vi.fn()) {
  const nodeMap: {
    trigger: FocusableStub;
    menuItems: FocusableStub[];
    insideNode: { id: string };
    outsideNode: { id: string };
    container: { contains: (target: unknown) => boolean };
  } = {
    trigger: { focus: vi.fn<() => void>() },
    menuItems: [{ focus: vi.fn<() => void>() }, { focus: vi.fn<() => void>() }],
    insideNode: { id: 'inside' },
    outsideNode: { id: 'outside' },
    container: {
      contains(target: unknown): boolean {
        return (
          target === nodeMap.insideNode ||
          target === nodeMap.trigger ||
          nodeMap.menuItems.includes(target as FocusableStub)
        );
      },
    },
  };

  let currentView = initialView;

  const render = (nextView: WorkspaceView = currentView) => {
    currentView = nextView;
    stateCursor = 0;
    refCursor = 0;
    effectCursor = 0;
    pendingEffects = [];
    const tree = (Header as unknown as (props: { currentView: WorkspaceView; onNavigate: (v: WorkspaceView) => void }) => React.ReactElement)({
      currentView,
      onNavigate,
    });
    attachRefs(tree, nodeMap);
    flushEffects();
    return tree;
  };

  return { render, onNavigate, nodeMap };
}

function createKeyEvent(key: string) {
  return {
    key,
    preventDefault: vi.fn(),
    stopPropagation: vi.fn(),
  } as unknown as React.KeyboardEvent<HTMLElement>;
}

function createMouseEvent(detail: number) {
  return {
    detail,
    preventDefault: vi.fn(),
    stopPropagation: vi.fn(),
  } as unknown as React.MouseEvent<HTMLButtonElement>;
}

describe('Header', () => {
  const mockedUseDeskBooking = vi.mocked(DeskBookingContext.useDeskBooking);
  const mockedUseAuth = vi.mocked(AuthHook.useAuth);
  let docStub: DocumentStub;

  beforeEach(() => {
    resetHookState();
    vi.clearAllMocks();
    docStub = createDocumentStub();
    vi.stubGlobal('document', docStub);
    mockedUseAuth.mockReturnValue(createAuthMock());
  });

  afterEach(() => {
    resetHookState();
    vi.unstubAllGlobals();
  });

  it('hides My Team, Office Management, and top-level Office Directory for staff users', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: employeeUser })
    );

    const { render } = createHarness('book');
    const tree = render();
    const text = extractText(tree);

    const primaryNav = findElements(tree, el => el.type === 'nav')[0];
    const primaryNavText = extractText(primaryNav);
    const mobileNav = findElements(
      tree,
      el => el.type === 'div' && typeof el.props.className === 'string' && el.props.className.includes('md:hidden')
    )[0];
    const mobileNavText = extractText(mobileNav);

    expect(text).toContain('Deskination');
    expect(text).not.toContain('Hybrid Workspace');
    expect(primaryNav.props['aria-label']).toBe('Primary');
    expect(primaryNavText).toContain('Book a Desk');
    expect(primaryNavText).toContain('My Dashboard');
    expect(primaryNavText).not.toContain('Office Directory');
    expect(primaryNavText).not.toContain('My Team');
    expect(primaryNavText).not.toContain('Office Management');

    expect(mobileNavText).toContain('Book a Desk');
    expect(mobileNavText).toContain('My Dashboard');
    expect(mobileNavText).not.toContain('Directory');
    expect(mobileNavText).not.toContain('My Team');
    expect(mobileNavText).not.toContain('Office Admin');
    expect(mobileNavText).toContain('Profile');

    const authBadge = findElements(
      tree,
      el => el.props.role === 'img' && el.props['aria-label'] === 'Authenticated via Firebase Auth'
    );
    expect(authBadge).toHaveLength(1);
    expect(authBadge[0].props.title).toBe('Authenticated via Firebase Auth');

    expect(text).toContain('Alex Morgan');
    expect(text).toContain('Engineering');
    expect(text).toContain('AM');
    expect(text).not.toContain('Office Admin');

    const trigger = findElements(tree, el => el.type === 'button' && el.props['aria-haspopup'] === 'menu')[0];
    expect(trigger.props['aria-expanded']).toBe(false);
    expect(trigger.props['aria-controls']).toBe('header-test-id-profile-menu');
    expect(trigger.props['aria-label']).toBe('Alex Morgan, profile and directory');
    expect(trigger.props['data-active']).toBeUndefined();
    expect(findElements(tree, el => el.props.role === 'menu')).toHaveLength(0);
  });

  it('shows My Team and hides Office Management for manager users', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: managerUser })
    );

    const { render } = createHarness('team');
    const tree = render();
    const text = extractText(tree);

    expect(text).toContain('Priya Patel');
    expect(text).toContain('Team Manager');
    expect(text).toContain('My Team');
    expect(text).not.toContain('Office Management');
    expect(text).not.toContain('Office Directory');
  });

  it('displays Office Admin label, My Team, and Office Management for admin users and marks profile view active', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: adminUser })
    );

    const { render } = createHarness('profile');
    const tree = render();
    const text = extractText(tree);

    expect(text).toContain('Elena Rostova');
    expect(text).toContain('Office Admin');
    expect(text).toContain('My Team');
    expect(text).toContain('Office Management');
    expect(text).toContain('ER');

    const trigger = findElements(tree, el => el.type === 'button' && el.props['aria-haspopup'] === 'menu')[0];
    expect(trigger.props['data-active']).toBe('true');
    expect(String(trigger.props.className)).toContain('border-indigo-600');
  });

  it('displays Platform Owner label, My Team, and Office Management for owner users', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: ownerUser })
    );

    const { render } = createHarness('book');
    const tree = render();
    const text = extractText(tree);

    expect(text).toContain('Sean Rafferty');
    expect(text).toContain('Platform Owner');
    expect(text).toContain('My Team');
    expect(text).toContain('Office Management');
    expect(text).toContain('SR');
  });

  it('toggles the nested profile menu on trigger click and exposes Profile and Office Directory items', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: employeeUser })
    );

    const { render, nodeMap } = createHarness('book');
    let tree = render();

    const triggerClosed = findElements(tree, el => el.type === 'button' && el.props['aria-haspopup'] === 'menu')[0];
    (triggerClosed.props.onClick as (e: React.MouseEvent<HTMLButtonElement>) => void)(createMouseEvent(1));

    tree = render();
    const triggerOpen = findElements(tree, el => el.type === 'button' && el.props['aria-haspopup'] === 'menu')[0];
    const menu = findElements(tree, el => el.props.role === 'menu')[0];
    const items = findElements(tree, el => el.type === 'button' && el.props.role === 'menuitem');

    expect(triggerOpen.props['aria-expanded']).toBe(true);
    expect(menu).toBeDefined();
    expect(menu.props.id).toBe(triggerOpen.props['aria-controls']);
    expect(menu.props['aria-labelledby']).toBe(triggerOpen.props.id);
    expect(items).toHaveLength(2);
    expect(extractText(items[0])).toBe('Profile');
    expect(extractText(items[1])).toBe('Office Directory');
    // Pointer click should not auto-focus the first menu item
    expect(nodeMap.menuItems[0].focus).not.toHaveBeenCalled();

    // Clicking the open trigger closes the menu
    (triggerOpen.props.onClick as (e: React.MouseEvent<HTMLButtonElement>) => void)(createMouseEvent(1));
    tree = render();
    expect(findElements(tree, el => el.props.role === 'menu')).toHaveLength(0);
    expect(
      findElements(tree, el => el.type === 'button' && el.props['aria-haspopup'] === 'menu')[0].props['aria-expanded']
    ).toBe(false);
  });

  it('navigates to Office Directory and Profile from the nested menu and closes the menu', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: employeeUser })
    );

    const onNavigate = vi.fn();
    const { render, nodeMap } = createHarness('book', onNavigate);
    let tree = render();

    // Open via pointer and choose Office Directory
    (findElements(tree, el => el.props['aria-haspopup'] === 'menu')[0].props.onClick as (e: React.MouseEvent<HTMLButtonElement>) => void)(createMouseEvent(1));
    tree = render();
    const directoryItem = findElements(tree, el => el.props.role === 'menuitem')[1];
    (directoryItem.props.onClick as (e: React.MouseEvent<HTMLButtonElement>) => void)(createMouseEvent(1));
    tree = render();

    expect(onNavigate).toHaveBeenCalledWith('directory');
    expect(findElements(tree, el => el.props.role === 'menu')).toHaveLength(0);
    expect(nodeMap.trigger.focus).not.toHaveBeenCalled();

    // Open via keyboard click (detail === 0) and choose Profile — restores focus to trigger
    (findElements(tree, el => el.props['aria-haspopup'] === 'menu')[0].props.onClick as (e: React.MouseEvent<HTMLButtonElement>) => void)(createMouseEvent(0));
    tree = render();
    expect(nodeMap.menuItems[0].focus).toHaveBeenCalledTimes(1);
    const profileItem = findElements(tree, el => el.props.role === 'menuitem')[0];
    (profileItem.props.onClick as (e: React.MouseEvent<HTMLButtonElement>) => void)(createMouseEvent(0));
    tree = render();

    expect(onNavigate).toHaveBeenCalledWith('profile');
    expect(findElements(tree, el => el.props.role === 'menu')).toHaveLength(0);
    expect(nodeMap.trigger.focus).toHaveBeenCalledTimes(1);
  });

  it('supports ArrowDown, ArrowUp, Home, End, Escape, and Tab keyboard navigation', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: employeeUser })
    );

    const { render, nodeMap } = createHarness('book');
    let tree = render();

    // ArrowDown on closed trigger opens and focuses first item (Profile)
    const triggerKeyDown = findElements(tree, el => el.props['aria-haspopup'] === 'menu')[0].props.onKeyDown as (
      e: React.KeyboardEvent<HTMLElement>
    ) => void;
    const arrowDownOpen = createKeyEvent('ArrowDown');
    triggerKeyDown(arrowDownOpen);
    expect(arrowDownOpen.preventDefault).toHaveBeenCalled();
    tree = render();
    expect(nodeMap.menuItems[0].focus).toHaveBeenCalledTimes(1);

    // ArrowDown inside menu moves to Office Directory
    let menuKeyDown = findElements(tree, el => el.props.role === 'menu')[0].props.onKeyDown as (
      e: React.KeyboardEvent<HTMLElement>
    ) => void;
    menuKeyDown(createKeyEvent('ArrowDown'));
    tree = render();
    expect(nodeMap.menuItems[1].focus).toHaveBeenCalledTimes(1);

    // ArrowDown wraps back to Profile
    menuKeyDown = findElements(tree, el => el.props.role === 'menu')[0].props.onKeyDown as (
      e: React.KeyboardEvent<HTMLElement>
    ) => void;
    menuKeyDown(createKeyEvent('ArrowDown'));
    tree = render();
    expect(nodeMap.menuItems[0].focus).toHaveBeenCalledTimes(2);

    // ArrowUp wraps to Office Directory
    menuKeyDown = findElements(tree, el => el.props.role === 'menu')[0].props.onKeyDown as (
      e: React.KeyboardEvent<HTMLElement>
    ) => void;
    menuKeyDown(createKeyEvent('ArrowUp'));
    tree = render();
    expect(nodeMap.menuItems[1].focus).toHaveBeenCalledTimes(2);

    // Home moves to Profile, End moves to Office Directory
    menuKeyDown = findElements(tree, el => el.props.role === 'menu')[0].props.onKeyDown as (
      e: React.KeyboardEvent<HTMLElement>
    ) => void;
    menuKeyDown(createKeyEvent('Home'));
    tree = render();
    expect(nodeMap.menuItems[0].focus).toHaveBeenCalledTimes(3);

    menuKeyDown = findElements(tree, el => el.props.role === 'menu')[0].props.onKeyDown as (
      e: React.KeyboardEvent<HTMLElement>
    ) => void;
    menuKeyDown(createKeyEvent('End'));
    tree = render();
    expect(nodeMap.menuItems[1].focus).toHaveBeenCalledTimes(3);

    // Escape closes menu and restores focus to trigger
    const escapeEvent = createKeyEvent('Escape');
    menuKeyDown = findElements(tree, el => el.props.role === 'menu')[0].props.onKeyDown as (
      e: React.KeyboardEvent<HTMLElement>
    ) => void;
    menuKeyDown(escapeEvent);
    tree = render();
    expect(escapeEvent.preventDefault).toHaveBeenCalled();
    expect(escapeEvent.stopPropagation).toHaveBeenCalled();
    expect(findElements(tree, el => el.props.role === 'menu')).toHaveLength(0);
    expect(nodeMap.trigger.focus).toHaveBeenCalledTimes(1);

    // ArrowUp on closed trigger opens and focuses last item (Office Directory)
    (findElements(tree, el => el.props['aria-haspopup'] === 'menu')[0].props.onKeyDown as (
      e: React.KeyboardEvent<HTMLElement>
    ) => void)(createKeyEvent('ArrowUp'));
    tree = render();
    expect(nodeMap.menuItems[1].focus).toHaveBeenCalledTimes(4);

    // Tab closes menu and returns focus to trigger without preventing default tabbing
    const tabEvent = createKeyEvent('Tab');
    (findElements(tree, el => el.props.role === 'menu')[0].props.onKeyDown as (
      e: React.KeyboardEvent<HTMLElement>
    ) => void)(tabEvent);
    tree = render();
    expect(tabEvent.preventDefault).not.toHaveBeenCalled();
    expect(findElements(tree, el => el.props.role === 'menu')).toHaveLength(0);
    expect(nodeMap.trigger.focus).toHaveBeenCalledTimes(2);
  });

  it('dismisses the menu on outside pointerdown, outside focusin, and document Escape, but not inside pointerdown', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: employeeUser })
    );

    const { render, nodeMap } = createHarness('book');
    let tree = render();

    // Open menu
    (findElements(tree, el => el.props['aria-haspopup'] === 'menu')[0].props.onClick as (e: React.MouseEvent<HTMLButtonElement>) => void)(createMouseEvent(1));
    tree = render();
    expect(findElements(tree, el => el.props.role === 'menu')).toHaveLength(1);

    // Inside pointerdown keeps menu open
    docStub.dispatch('pointerdown', { target: nodeMap.insideNode });
    tree = render();
    expect(findElements(tree, el => el.props.role === 'menu')).toHaveLength(1);

    // Outside pointerdown closes menu
    docStub.dispatch('pointerdown', { target: nodeMap.outsideNode });
    tree = render();
    expect(findElements(tree, el => el.props.role === 'menu')).toHaveLength(0);

    // Reopen and verify outside focusin closes menu
    (findElements(tree, el => el.props['aria-haspopup'] === 'menu')[0].props.onClick as (e: React.MouseEvent<HTMLButtonElement>) => void)(createMouseEvent(1));
    tree = render();
    docStub.dispatch('focusin', { target: nodeMap.outsideNode });
    tree = render();
    expect(findElements(tree, el => el.props.role === 'menu')).toHaveLength(0);

    // Reopen and verify document Escape closes menu and restores focus when activeElement is inside
    (findElements(tree, el => el.props['aria-haspopup'] === 'menu')[0].props.onClick as (e: React.MouseEvent<HTMLButtonElement>) => void)(createMouseEvent(1));
    tree = render();
    docStub.activeElement = nodeMap.menuItems[0];
    const esc = { key: 'Escape', preventDefault: vi.fn() };
    docStub.dispatch('keydown', esc);
    tree = render();
    expect(esc.preventDefault).toHaveBeenCalled();
    expect(findElements(tree, el => el.props.role === 'menu')).toHaveLength(0);
    expect(nodeMap.trigger.focus).toHaveBeenCalledTimes(1);
  });

  it('indicates active route states for directory, profile, and book views', () => {
    mockedUseDeskBooking.mockReturnValue(
      createDeskContextMock({ currentUser: employeeUser })
    );

    // Directory view: profile trigger active, Office Directory menuitem has aria-current="page"
    const dirHarness = createHarness('directory');
    let dirTree = dirHarness.render();
    let dirTrigger = findElements(dirTree, el => el.props['aria-haspopup'] === 'menu')[0];
    expect(dirTrigger.props['data-active']).toBe('true');
    expect(String(dirTrigger.props.className)).toContain('border-indigo-600');
    (dirTrigger.props.onClick as (e: React.MouseEvent<HTMLButtonElement>) => void)(createMouseEvent(1));
    dirTree = dirHarness.render();
    const dirItems = findElements(dirTree, el => el.props.role === 'menuitem');
    expect(dirItems[0].props['aria-current']).toBeUndefined();
    expect(dirItems[1].props['aria-current']).toBe('page');

    // Profile view: profile trigger active, Profile menuitem has aria-current="page"
    resetHookState();
    const profHarness = createHarness('profile');
    let profTree = profHarness.render();
    const profTrigger = findElements(profTree, el => el.props['aria-haspopup'] === 'menu')[0];
    expect(profTrigger.props['data-active']).toBe('true');
    (profTrigger.props.onClick as (e: React.MouseEvent<HTMLButtonElement>) => void)(createMouseEvent(1));
    profTree = profHarness.render();
    const profItems = findElements(profTree, el => el.props.role === 'menuitem');
    expect(profItems[0].props['aria-current']).toBe('page');
    expect(profItems[1].props['aria-current']).toBeUndefined();

    // Book view: profile trigger inactive, Book a Desk has aria-current="page"
    resetHookState();
    const bookHarness = createHarness('book');
    const bookTree = bookHarness.render();
    const bookTrigger = findElements(bookTree, el => el.props['aria-haspopup'] === 'menu')[0];
    expect(bookTrigger.props['data-active']).toBeUndefined();
    const primaryNav = findElements(bookTree, el => el.type === 'nav')[0];
    const bookBtn = findElements(
      primaryNav,
      el => el.type === 'button' && extractText(el) === 'Book a Desk'
    )[0];
    expect(bookBtn.props['aria-current']).toBe('page');
  });
});
