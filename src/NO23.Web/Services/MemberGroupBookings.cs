using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Enums;

namespace NO23.Web.Services;

// A member is in one place at a time: a one-to-one lesson may not overlap one of their
// group class bookings, and a group booking may not overlap their lesson or another booking.
public static class MemberGroupBookings
{
    public sealed record Booking(DateTime StartsAtUtc, int DurationMinutes, string ClassName)
    {
        public bool Overlaps(DateTime startUtc, int minutes) =>
            StartsAtUtc < startUtc.AddMinutes(minutes) && StartsAtUtc.AddMinutes(DurationMinutes) > startUtc;
    }

    // The member's live group bookings that overlap [fromUtc, untilUtc).
    public static Task<List<Booking>> ListAsync(ApplicationDbContext db, int memberProfileId, DateTime fromUtc,
        DateTime untilUtc, int? excludedClassSessionId = null) =>
        db.ClassReservations.AsNoTracking()
            .Where(reservation => reservation.MemberProfileId == memberProfileId &&
                reservation.Status == ClassReservationStatus.Reserved &&
                reservation.ClassSessionId != (excludedClassSessionId ?? 0) &&
                reservation.ClassSession.Status == ClassSessionStatus.Scheduled &&
                reservation.ClassSession.GroupClass.IsActive &&
                reservation.ClassSession.StartsAtUtc < untilUtc &&
                reservation.ClassSession.StartsAtUtc.AddMinutes(reservation.ClassSession.GroupClass.DurationMinutes) > fromUtc)
            .OrderBy(reservation => reservation.ClassSession.StartsAtUtc)
            .Select(reservation => new Booking(reservation.ClassSession.StartsAtUtc,
                reservation.ClassSession.GroupClass.DurationMinutes, reservation.ClassSession.GroupClass.Name))
            .ToListAsync();

    // Null when the member has no group booking in the slot, otherwise which one and when.
    public static async Task<string?> ClashAsync(ApplicationDbContext db, int memberProfileId, DateTime startUtc,
        int minutes, int? excludedClassSessionId = null) =>
        (await ListAsync(db, memberProfileId, startUtc, startUtc.AddMinutes(minutes), excludedClassSessionId))
            .FirstOrDefault() is { } booking
            ? CalendarConflictText.MemberGroupBooking(booking.StartsAtUtc, booking.DurationMinutes, booking.ClassName)
            : null;
}
