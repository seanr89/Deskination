import type { Desk, FloorElement } from '../types/deskBooking';

export interface DeskPositionPatch {
  id: string;
  position: { x: number; y: number };
  rotation: number;
}

export interface FloorLayoutDiff {
  addedDesks: Desk[];
  metadataUpdatedDesks: Desk[];
  positionUpdates: DeskPositionPatch[];
  deletedDeskIds: string[];
  elementsChanged: boolean;
  hasChanges: boolean;
}

function areStringArraysEqual(a: readonly string[] | undefined, b: readonly string[] | undefined): boolean {
  const left = a ?? [];
  const right = b ?? [];
  if (left.length !== right.length) return false;
  for (let i = 0; i < left.length; i++) {
    if (left[i] !== right[i]) return false;
  }
  return true;
}

function hasDeskMetadataChanged(original: Desk, current: Desk): boolean {
  return (
    original.code !== current.code ||
    original.name !== current.name ||
    original.locationId !== current.locationId ||
    original.floorId !== current.floorId ||
    original.zoneId !== current.zoneId ||
    original.deskType !== current.deskType ||
    (original.allocationType ?? undefined) !== (current.allocationType ?? undefined) ||
    (original.designatedUserId ?? undefined) !== (current.designatedUserId ?? undefined) ||
    (original.designatedUserName ?? undefined) !== (current.designatedUserName ?? undefined) ||
    (original.designatedDepartment ?? undefined) !== (current.designatedDepartment ?? undefined) ||
    Boolean(original.requiresApproval) !== Boolean(current.requiresApproval) ||
    !areStringArraysEqual(original.equipment, current.equipment) ||
    original.status !== current.status ||
    (original.notes ?? undefined) !== (current.notes ?? undefined)
  );
}

function hasDeskPositionOrRotationChanged(original: Desk, current: Desk): boolean {
  return (
    original.position.x !== current.position.x ||
    original.position.y !== current.position.y ||
    (original.rotation ?? 0) !== (current.rotation ?? 0)
  );
}

function areFloorElementsEqual(original: readonly FloorElement[], current: readonly FloorElement[]): boolean {
  if (original.length !== current.length) return false;
  for (let i = 0; i < original.length; i++) {
    const a = original[i];
    const b = current[i];
    if (
      a.id !== b.id ||
      a.name !== b.name ||
      a.type !== b.type ||
      a.x !== b.x ||
      a.y !== b.y ||
      a.width !== b.width ||
      a.height !== b.height ||
      (a.label ?? undefined) !== (b.label ?? undefined)
    ) {
      return false;
    }
  }
  return true;
}

/**
 * Computes strictly disjoint change sets for saving an edited floor layout:
 * - Newly added desks appear only in `addedDesks` (never in `positionUpdates` or `metadataUpdatedDesks`).
 * - Existing desks with any metadata change appear only in `metadataUpdatedDesks` (their full PUT
 *   payload already carries the latest position & rotation, preventing any PATCH/PUT race).
 * - Existing desks with only position or rotation changes appear in `positionUpdates`.
 * - Removed desks appear in `deletedDeskIds`.
 */
export function computeFloorLayoutDiff(
  originalDesks: readonly Desk[],
  localDesks: readonly Desk[],
  originalElements: readonly FloorElement[],
  localElements: readonly FloorElement[]
): FloorLayoutDiff {
  const originalDeskById = new Map<string, Desk>();
  for (const desk of originalDesks) {
    originalDeskById.set(desk.id, desk);
  }

  const localDeskIds = new Set<string>();
  const addedDesks: Desk[] = [];
  const metadataUpdatedDesks: Desk[] = [];
  const positionUpdates: DeskPositionPatch[] = [];

  for (const localDesk of localDesks) {
    localDeskIds.add(localDesk.id);
    const original = originalDeskById.get(localDesk.id);

    if (!original) {
      addedDesks.push(localDesk);
      continue;
    }

    if (hasDeskMetadataChanged(original, localDesk)) {
      metadataUpdatedDesks.push(localDesk);
    } else if (hasDeskPositionOrRotationChanged(original, localDesk)) {
      positionUpdates.push({
        id: localDesk.id,
        position: localDesk.position,
        rotation: localDesk.rotation ?? 0,
      });
    }
  }

  const deletedDeskIds: string[] = [];
  for (const originalDesk of originalDesks) {
    if (!localDeskIds.has(originalDesk.id)) {
      deletedDeskIds.push(originalDesk.id);
    }
  }

  const elementsChanged = !areFloorElementsEqual(originalElements, localElements);
  const hasChanges =
    addedDesks.length > 0 ||
    metadataUpdatedDesks.length > 0 ||
    positionUpdates.length > 0 ||
    deletedDeskIds.length > 0 ||
    elementsChanged;

  return {
    addedDesks,
    metadataUpdatedDesks,
    positionUpdates,
    deletedDeskIds,
    elementsChanged,
    hasChanges,
  };
}
