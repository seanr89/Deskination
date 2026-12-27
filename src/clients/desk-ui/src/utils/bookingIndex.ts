import type { Booking, BookingStatus, Floor, Location } from '../types/deskBooking';

export function isActiveBookingStatus(status: BookingStatus): boolean {
  return status !== 'cancelled' && status !== 'rejected';
}

export function makeLocationFloorKey(locationId: string, floorId: string): string {
  return `${locationId}\0${floorId}`;
}

export function makeDateLocationKey(date: string, locationId: string): string {
  return `${date}\0${locationId}`;
}

export function indexActiveBookingsForDateByDesk(
  bookings: readonly Booking[],
  targetDate: string
): Map<string, Booking[]> {
  const byDesk = new Map<string, Booking[]>();
  for (const booking of bookings) {
    if (booking.date !== targetDate || !isActiveBookingStatus(booking.status)) {
      continue;
    }
    let list = byDesk.get(booking.deskId);
    if (!list) {
      list = [];
      byDesk.set(booking.deskId, list);
    }
    list.push(booking);
  }
  return byDesk;
}

export function indexActiveBookingsForDateByUser(
  bookings: readonly Booking[],
  targetDate: string
): Map<string, Booking> {
  const byUser = new Map<string, Booking>();
  for (const booking of bookings) {
    if (booking.date !== targetDate || !isActiveBookingStatus(booking.status)) {
      continue;
    }
    if (!byUser.has(booking.userId)) {
      byUser.set(booking.userId, booking);
    }
  }
  return byUser;
}

export function indexActiveBookingsByDateForLocation(
  bookings: readonly Booking[],
  locationId: string
): Map<string, Booking[]> {
  const byDate = new Map<string, Booking[]>();
  for (const booking of bookings) {
    if (booking.locationId !== locationId || !isActiveBookingStatus(booking.status)) {
      continue;
    }
    let list = byDate.get(booking.date);
    if (!list) {
      list = [];
      byDate.set(booking.date, list);
    }
    list.push(booking);
  }
  return byDate;
}

export function indexLocationsById(locations: readonly Location[]): Map<string, Location> {
  const map = new Map<string, Location>();
  for (const loc of locations) {
    map.set(loc.id, loc);
  }
  return map;
}

export function indexFloorsByLocationAndId(locations: readonly Location[]): Map<string, Floor> {
  const map = new Map<string, Floor>();
  for (const loc of locations) {
    for (const floor of loc.floors ?? []) {
      map.set(makeLocationFloorKey(loc.id, floor.id), floor);
    }
  }
  return map;
}
