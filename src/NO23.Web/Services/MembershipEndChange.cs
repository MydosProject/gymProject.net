using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Enums;

namespace NO23.Web.Services;

// When a membership is made to end earlier (end date moved back, or a shorter package chosen), the
// lessons and group bookings planned after the new end would otherwise stay in the calendar and make
// the credit table look off. The admin sees them first and cancels them on purpose; credits come back.
public static class MembershipEndChange
{
    public sealed record PlannedLesson(int Id, int TrainerId, DateTime StartsAtUtc);
    public sealed record PlannedReservation(int Id, int SessionId, DateTime StartsAtUtc);

    public sealed record Bookings(IReadOnlyList<PlannedLesson> Lessons, IReadOnlyList<PlannedReservation> Reservations)
    {
        public int Count => Lessons.Count + Reservations.Count;

        public string Describe()
        {
            var first = Lessons.Select(item => item.StartsAtUtc).Concat(Reservations.Select(item => item.StartsAtUtc)).Min();
            return $"Yeni bitiş tarihinden sonra {Lessons.Count} birebir ders ve {Reservations.Count} grup rezervasyonu var " +
                $"(ilki {ClubTime.ToLocal(first):dd.MM.yyyy HH:mm}).";
        }
    }

    public static async Task<Bookings> AfterAsync(ApplicationDbContext db, int memberId, DateTime endUtc)
    {
        var lessons = await db.PersonalTrainingSessions.AsNoTracking()
            .Where(lesson => lesson.MemberProfileId == memberId && lesson.StartsAtUtc > endUtc &&
                (lesson.Status == PersonalTrainingSessionStatus.Scheduled || lesson.Status == PersonalTrainingSessionStatus.Postponed))
            .OrderBy(lesson => lesson.StartsAtUtc)
            .Select(lesson => new PlannedLesson(lesson.Id, lesson.TrainerId, lesson.StartsAtUtc))
            .ToListAsync();
        var reservations = await db.ClassReservations.AsNoTracking()
            .Where(reservation => reservation.MemberProfileId == memberId && reservation.Status == ClassReservationStatus.Reserved &&
                reservation.ClassSession.Status == ClassSessionStatus.Scheduled && reservation.ClassSession.StartsAtUtc > endUtc)
            .OrderBy(reservation => reservation.ClassSession.StartsAtUtc)
            .Select(reservation => new PlannedReservation(reservation.Id, reservation.ClassSessionId, reservation.ClassSession.StartsAtUtc))
            .ToListAsync();
        return new Bookings(lessons, reservations);
    }

    // Cancels through the calendar and booking services (each keeps its own credit rules); stops at the
    // first refusal and reports it.
    public static async Task<string?> CancelAsync(ApplicationDbContext db, Bookings bookings, string changedByUserId)
    {
        var calendar = new PersonalTrainingCalendarService(db);
        foreach (var lesson in bookings.Lessons)
        {
            var result = await calendar.ChangeStatusAsync(lesson.TrainerId, lesson.Id, PersonalTrainingSessionStatus.Cancelled,
                null, changedByUserId, "Üyelik bitişi öne alındığı için iptal edildi.");
            if (!result.Succeeded) return $"{ClubTime.ToLocal(lesson.StartsAtUtc):dd.MM.yyyy HH:mm} dersi iptal edilemedi: {result.Message}";
        }

        var reservations = new ClassReservationService(db);
        foreach (var reservation in bookings.Reservations)
        {
            var result = await reservations.CancelByAdminAsync(reservation.SessionId, reservation.Id);
            if (!result.Succeeded) return $"{ClubTime.ToLocal(reservation.StartsAtUtc):dd.MM.yyyy HH:mm} grup rezervasyonu iptal edilemedi: {result.ErrorMessage}";
        }

        return null;
    }
}
