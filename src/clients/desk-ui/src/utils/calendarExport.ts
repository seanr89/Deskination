import { Booking } from '../types/deskBooking';

/**
 * Escapes arbitrary user/workspace strings per RFC 5545 Section 3.3.11 (TEXT)
 * and strips disallowed C0/DEL control characters so untrusted values cannot
 * inject extra calendar properties or components via CR/LF sequences.
 */
export function escapeIcsText(value: string): string {
  return (
    value
      // eslint-disable-next-line no-control-regex
      .replace(/[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/g, '')
      .replace(/\\/g, '\\\\')
      .replace(/\r\n|\r|\n/g, '\\n')
      .replace(/;/g, '\\;')
      .replace(/,/g, '\\,')
  );
}

function sanitizeIcsToken(value: string): string {
  // eslint-disable-next-line no-control-regex
  return value.replace(/[\u0000-\u001F\u007F\s]+/g, '');
}

function sanitizeFilenameSegment(value: string): string {
  return value.replace(/[^a-zA-Z0-9._-]/g, '_');
}

export function downloadCalendarEvent(booking: Booking) {
  // Convert date and slot into start and end times (YYYY-MM-DD -> YYYYMMDD)
  const dateClean = booking.date.replace(/[^0-9]/g, '');

  let startHour = '083000';
  let endHour = '180000';

  if (booking.slot === 'morning') {
    startHour = '083000';
    endHour = '130000';
  } else if (booking.slot === 'afternoon') {
    startHour = '133000';
    endHour = '180000';
  }

  const dtStart = `${dateClean}T${startHour}`;
  const dtEnd = `${dateClean}T${endHour}`;
  const now = new Date().toISOString().replace(/[-:]/g, '').split('.')[0] + 'Z';

  const escapedDeskCode = escapeIcsText(booking.deskCode);
  const escapedDeskName = escapeIcsText(booking.deskName);
  const escapedLocationName = escapeIcsText(booking.locationName);
  const escapedFloorName = escapeIcsText(booking.floorName);
  const escapedSlotLabel = escapeIcsText(booking.slot.replace(/_/g, ' ').toUpperCase());
  const escapedUserName = escapeIcsText(booking.userName);
  const escapedUserDepartment = escapeIcsText(booking.userDepartment);

  const summary = `Office Desk Booking: ${escapedDeskCode} (${escapedLocationName})`;
  const description = `Deskination Reservation\\nLocation: ${escapedLocationName} - ${escapedFloorName}\\nDesk: ${escapedDeskName} (${escapedDeskCode})\\nSlot: ${escapedSlotLabel}\\nReserved for: ${escapedUserName} (${escapedUserDepartment})`;
  const location = escapeIcsText(`${booking.locationName}, ${booking.floorName}`);
  const safeUidId = sanitizeIcsToken(booking.id);

  const icsContent = [
    'BEGIN:VCALENDAR',
    'VERSION:2.0',
    'PRODID:-//Deskination Workplace//Desk Booking//EN',
    'CALSCALE:GREGORIAN',
    'METHOD:PUBLISH',
    'BEGIN:VEVENT',
    `UID:booking-${safeUidId}@deskination.internal`,
    `DTSTAMP:${now}`,
    `DTSTART:${dtStart}`,
    `DTEND:${dtEnd}`,
    `SUMMARY:${summary}`,
    `DESCRIPTION:${description}`,
    `LOCATION:${location}`,
    'STATUS:CONFIRMED',
    'END:VEVENT',
    'END:VCALENDAR',
  ].join('\r\n');

  const blob = new Blob([icsContent], { type: 'text/calendar;charset=utf-8' });
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.setAttribute(
    'download',
    `deskination-${sanitizeFilenameSegment(booking.deskCode)}-${sanitizeFilenameSegment(booking.date)}.ics`
  );
  document.body.appendChild(link);
  link.click();
  document.body.removeChild(link);
  URL.revokeObjectURL(url);
}
