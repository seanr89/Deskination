import { describe, it, expect } from 'vitest';
import {
  indexActiveBookingsByDateForLocation,
  indexActiveBookingsForDateByDesk,
  indexActiveBookingsForDateByUser,
  indexFloorsByLocationAndId,
  indexLocationsById,
  isActiveBookingStatus,
  makeDateLocationKey,
  makeLocationFloorKey,
} from '../bookingIndex';
import type { Booking, Location } from '../../types/deskBooking';

function makeBooking(overrides: Partial<Booking> = {}): Booking {
  return {
    id: 'bkg-1',
    deskId: 'desk-1',
    deskCode: 'LDN-401',
    deskName: 'Desk 401',
    locationId: 'loc-london',
    locationName: 'London HQ',
    floorId: 'flr-4',
    floorName: 'Level 4',
    userId: 'usr-1',
    userName: 'Alex Morgan',
    userEmail: 'alex@deskination.io',
    userDepartment: 'Engineering',
    date: '2026-11-15',
    slot: 'morning',
    status: 'confirmed',
    createdAt: '2026-11-10T09:00:00.000Z',
    ...overrides,
  };
}

describe('bookingIndex', () => {
  it('identifies active vs terminal booking statuses', () => {
    expect(isActiveBookingStatus('confirmed')).toBe(true);
    expect(isActiveBookingStatus('checked_in')).toBe(true);
    expect(isActiveBookingStatus('pending_approval')).toBe(true);
    expect(isActiveBookingStatus('cancelled')).toBe(false);
    expect(isActiveBookingStatus('rejected')).toBe(false);
  });

  it('indexes active bookings for a target date by deskId', () => {
    const bookings: Booking[] = [
      makeBooking({ id: 'b1', deskId: 'd-1', slot: 'morning', status: 'confirmed' }),
      makeBooking({ id: 'b2', deskId: 'd-1', slot: 'afternoon', status: 'checked_in' }),
      makeBooking({ id: 'b3', deskId: 'd-1', status: 'cancelled' }),
      makeBooking({ id: 'b4', deskId: 'd-1', status: 'rejected' }),
      makeBooking({ id: 'b5', deskId: 'd-2', date: '2026-11-16', status: 'confirmed' }),
      makeBooking({ id: 'b6', deskId: 'd-3', status: 'pending_approval' }),
    ];

    const map = indexActiveBookingsForDateByDesk(bookings, '2026-11-15');
    expect(map.get('d-1')?.map(b => b.id)).toEqual(['b1', 'b2']);
    expect(map.get('d-2')).toBeUndefined();
    expect(map.get('d-3')?.map(b => b.id)).toEqual(['b6']);
  });

  it('indexes first active booking per user for a target date', () => {
    const bookings: Booking[] = [
      makeBooking({ id: 'b-cancelled', userId: 'u-1', status: 'cancelled' }),
      makeBooking({ id: 'b-rejected', userId: 'u-1', status: 'rejected' }),
      makeBooking({ id: 'b-first', userId: 'u-1', deskCode: 'LDN-401', status: 'confirmed' }),
      makeBooking({ id: 'b-second', userId: 'u-1', deskCode: 'LDN-402', status: 'checked_in' }),
      makeBooking({ id: 'b-other-day', userId: 'u-2', date: '2026-11-16', status: 'confirmed' }),
    ];

    const map = indexActiveBookingsForDateByUser(bookings, '2026-11-15');
    expect(map.get('u-1')?.id).toBe('b-first');
    expect(map.get('u-2')).toBeUndefined();
  });

  it('indexes active bookings by date for a single location', () => {
    const bookings: Booking[] = [
      makeBooking({ id: 'b1', locationId: 'loc-london', date: '2026-11-15' }),
      makeBooking({ id: 'b2', locationId: 'loc-london', date: '2026-11-15', status: 'checked_in' }),
      makeBooking({ id: 'b3', locationId: 'loc-london', date: '2026-11-15', status: 'cancelled' }),
      makeBooking({ id: 'b4', locationId: 'loc-belfast', date: '2026-11-15' }),
      makeBooking({ id: 'b5', locationId: 'loc-london', date: '2026-11-16' }),
    ];

    const map = indexActiveBookingsByDateForLocation(bookings, 'loc-london');
    expect(map.get('2026-11-15')?.map(b => b.id)).toEqual(['b1', 'b2']);
    expect(map.get('2026-11-16')?.map(b => b.id)).toEqual(['b5']);
    expect(map.size).toBe(2);
  });

  it('indexes locations and floors by composite keys', () => {
    const locations: Location[] = [
      {
        id: 'loc-1',
        name: 'London',
        city: 'London',
        country: 'UK',
        address: '100 Bishopsgate',
        timezone: 'Europe/London',
        advanceBookingDaysLimit: 30,
        openingHours: '08:00-18:00',
        description: 'HQ',
        floors: [
          { id: 'flr-1', locationId: 'loc-1', name: 'Level 1', level: 1, zones: [] },
        ],
      },
    ];

    const locMap = indexLocationsById(locations);
    const floorMap = indexFloorsByLocationAndId(locations);

    expect(locMap.get('loc-1')?.name).toBe('London');
    expect(floorMap.get(makeLocationFloorKey('loc-1', 'flr-1'))?.name).toBe('Level 1');
    expect(makeDateLocationKey('2026-11-15', 'loc-1')).not.toBe(
      makeDateLocationKey('2026-11-15', 'loc-2')
    );
  });
});
