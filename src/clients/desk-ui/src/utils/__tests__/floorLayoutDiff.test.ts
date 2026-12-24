import { describe, expect, it } from 'vitest';
import type { Desk, FloorElement } from '../../types/deskBooking';
import { computeFloorLayoutDiff } from '../floorLayoutDiff';

function makeDesk(overrides: Partial<Desk> = {}): Desk {
  return {
    id: 'desk-1',
    code: 'LDN-401',
    name: 'Desk 401',
    locationId: 'loc-london',
    floorId: 'flr-ldn-4',
    zoneId: 'zn-ldn-focus',
    deskType: 'standing',
    equipment: ['Monitor', 'USB-C'],
    status: 'active',
    position: { x: 20, y: 30 },
    rotation: 0,
    ...overrides,
  };
}

function makeElement(overrides: Partial<FloorElement> = {}): FloorElement {
  return {
    id: 'elem-1',
    name: 'Boardroom A',
    type: 'room',
    x: 80,
    y: 10,
    width: 15,
    height: 20,
    label: 'Conf Room A',
    ...overrides,
  };
}

describe('computeFloorLayoutDiff', () => {
  it('returns hasChanges = false and empty change lists when nothing changed', () => {
    const desks = [makeDesk({ id: 'd1' }), makeDesk({ id: 'd2', code: 'LDN-402' })];
    const elements = [makeElement()];

    const diff = computeFloorLayoutDiff(
      desks,
      desks.map(d => ({ ...d, position: { ...d.position }, equipment: [...d.equipment] })),
      elements,
      elements.map(el => ({ ...el }))
    );

    expect(diff.hasChanges).toBe(false);
    expect(diff.addedDesks).toEqual([]);
    expect(diff.metadataUpdatedDesks).toEqual([]);
    expect(diff.positionUpdates).toEqual([]);
    expect(diff.deletedDeskIds).toEqual([]);
    expect(diff.elementsChanged).toBe(false);
  });

  it('includes only moved or rotated desks in positionUpdates and zero in metadataUpdatedDesks', () => {
    const d1 = makeDesk({ id: 'd1', position: { x: 10, y: 10 }, rotation: 0 });
    const d2 = makeDesk({ id: 'd2', position: { x: 20, y: 20 }, rotation: 0 });
    const d3 = makeDesk({ id: 'd3', position: { x: 30, y: 30 }, rotation: 90 });

    const localDesks = [
      { ...d1, position: { x: 40, y: 50 } },
      { ...d2 }, // untouched
      { ...d3, rotation: 180 },
    ];

    const diff = computeFloorLayoutDiff([d1, d2, d3], localDesks, [], []);

    expect(diff.hasChanges).toBe(true);
    expect(diff.addedDesks).toEqual([]);
    expect(diff.metadataUpdatedDesks).toEqual([]);
    expect(diff.deletedDeskIds).toEqual([]);
    expect(diff.elementsChanged).toBe(false);
    expect(diff.positionUpdates).toEqual([
      { id: 'd1', position: { x: 40, y: 50 }, rotation: 0 },
      { id: 'd3', position: { x: 30, y: 30 }, rotation: 180 },
    ]);
  });

  it('places desks with metadata edits (including combined position + metadata edits) ONLY in metadataUpdatedDesks', () => {
    const d1 = makeDesk({ id: 'd1', code: 'LDN-401', position: { x: 10, y: 10 } });
    const d2 = makeDesk({ id: 'd2', name: 'Desk 402', position: { x: 20, y: 20 }, rotation: 0 });
    const d3 = makeDesk({ id: 'd3', status: 'active', position: { x: 30, y: 30 } });

    const localDesks = [
      { ...d1, code: 'LDN-999' }, // metadata only
      { ...d2, name: 'Renamed Desk', position: { x: 55, y: 65 }, rotation: 90 }, // metadata + position
      { ...d3 }, // untouched
    ];

    const diff = computeFloorLayoutDiff([d1, d2, d3], localDesks, [], []);

    expect(diff.hasChanges).toBe(true);
    expect(diff.positionUpdates).toEqual([]);
    expect(diff.metadataUpdatedDesks.map(d => d.id)).toEqual(['d1', 'd2']);
    expect(diff.metadataUpdatedDesks[1].position).toEqual({ x: 55, y: 65 });
    expect(diff.metadataUpdatedDesks[1].rotation).toBe(90);
  });

  it('separates added desks and deleted desks without overlapping positionUpdates or metadataUpdatedDesks', () => {
    const d1 = makeDesk({ id: 'd1' });
    const d2 = makeDesk({ id: 'd2', code: 'LDN-402' });
    const added = makeDesk({ id: 'desk-custom-123', code: 'LDN-403', position: { x: 70, y: 70 }, rotation: 90 });

    const diff = computeFloorLayoutDiff([d1, d2], [d1, added], [], []);

    expect(diff.hasChanges).toBe(true);
    expect(diff.addedDesks).toEqual([added]);
    expect(diff.deletedDeskIds).toEqual(['d2']);
    expect(diff.positionUpdates).toEqual([]);
    expect(diff.metadataUpdatedDesks).toEqual([]);
  });

  it('detects floor element edits accurately', () => {
    const el1 = makeElement({ id: 'e1', x: 10, width: 15 });
    const el2 = makeElement({ id: 'e2', name: 'Kitchen', type: 'kitchen', x: 50 });

    expect(computeFloorLayoutDiff([], [], [el1, el2], [el1, { ...el2, width: 22 }]).elementsChanged).toBe(true);
    expect(computeFloorLayoutDiff([], [], [el1, el2], [el1]).elementsChanged).toBe(true);
    expect(computeFloorLayoutDiff([], [], [el1], [el1, el2]).elementsChanged).toBe(true);
    expect(computeFloorLayoutDiff([], [], [el1, el2], [{ ...el1 }, { ...el2 }]).elementsChanged).toBe(false);
  });
});
