import type { BookingView } from '@/types'

/** A short, stable reference a driver can read to a guard: the first 8 hex characters of the booking id. */
export function bookingReference(id: string): string {
  const clean = id
    .replace(/[^a-z0-9]/gi, '')
    .slice(0, 8)
    .toUpperCase()
  return clean.replace(/(.{4})(?=.)/, '$1-')
}

const icsDate = (iso: string) =>
  new Date(iso)
    .toISOString()
    .replace(/[-:]/g, '')
    .replace(/\.\d{3}/, '')
const icsText = (value: string) => value.replace(/\\/g, '\\\\').replace(/;/g, '\\;').replace(/,/g, '\\,').replace(/\r?\n/g, '\\n')

/**
 * Builds a one-event-per-occurrence .ics for a booking and downloads it. Uses the UTC instants the API already
 * returns, so the calendar shows the lot-local time correctly in the reader's own zone.
 */
export function downloadBookingCalendar(booking: BookingView) {
  const reference = bookingReference(booking.id)
  const stamp = icsDate(new Date().toISOString())
  const location = [booking.lotName, booking.lotAddress].filter(Boolean).join(', ')
  const occurrences = booking.occurrences.length
    ? booking.occurrences
    : booking.startAtUtc && booking.endAtUtc
      ? [{ startAtUtc: booking.startAtUtc, endAtUtc: booking.endAtUtc }]
      : []
  const events = occurrences
    .map((occurrence, index) =>
      [
        'BEGIN:VEVENT',
        `UID:${booking.id}-${index}@carparker`,
        `DTSTAMP:${stamp}`,
        `DTSTART:${icsDate(occurrence.startAtUtc)}`,
        `DTEND:${icsDate(occurrence.endAtUtc)}`,
        `SUMMARY:${icsText(`Parking at ${booking.lotName} · bay ${booking.spotLabel}`)}`,
        `LOCATION:${icsText(location)}`,
        `DESCRIPTION:${icsText(`Booking ${reference}. Bay ${booking.spotLabel}.${booking.plateNo ? ` Plate ${booking.plateNo}.` : ''}`)}`,
        'STATUS:CONFIRMED',
        'END:VEVENT',
      ].join('\r\n'),
    )
    .join('\r\n')
  const body = [
    'BEGIN:VCALENDAR',
    'VERSION:2.0',
    'PRODID:-//CarParker//Booking//EN',
    'CALSCALE:GREGORIAN',
    'METHOD:PUBLISH',
    events,
    'END:VCALENDAR',
  ].join('\r\n')
  const url = URL.createObjectURL(new Blob([body], { type: 'text/calendar;charset=utf-8' }))
  const link = document.createElement('a')
  link.href = url
  link.download = `carparker-${reference}.ics`
  document.body.append(link)
  link.click()
  link.remove()
  URL.revokeObjectURL(url)
}
