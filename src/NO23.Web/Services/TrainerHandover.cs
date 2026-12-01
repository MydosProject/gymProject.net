using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;

namespace NO23.Web.Services;

// When a trainer leaves or is away, their upcoming work moves to another trainer in one step: planned
// one-to-one lessons, their group classes, assigned members and open requests. Nothing moves if the new
// trainer is busy at any of those times. A trainer with upcoming work cannot be made inactive.
public static class TrainerHandover
{
    public sealed record Workload(int Lessons, int GroupSessions, int AssignedMembers, int OpenRequests)
    {
        public bool HasUpcomingClasses => Lessons > 0 || GroupSessions > 0;
        public string Describe() =>
            $"{Lessons} birebir ders, {GroupSessions} grup dersi seansı, {AssignedMembers} atanmış üye ve {OpenRequests} bekleyen talep";
    }

    public static async Task<Workload> UpcomingAsync(ApplicationDbContext db, int trainerId, DateTime nowUtc) => new(
        await db.PersonalTrainingSessions.CountAsync(lesson => lesson.TrainerId == trainerId && lesson.StartsAtUtc > nowUtc &&
            (lesson.Status == PersonalTrainingSessionStatus.Scheduled || lesson.Status == PersonalTrainingSessionStatus.Postponed)),
        await db.ClassSessions.CountAsync(session => session.GroupClass.TrainerId == trainerId && session.GroupClass.IsActive &&
            session.Status == ClassSessionStatus.Scheduled && session.StartsAtUtc > nowUtc),
        await db.MemberProfiles.CountAsync(member => member.AssignedTrainerId == trainerId),
        await db.PersonalTrainingRequests.CountAsync(request => request.TrainerId == trainerId &&
            (request.Status == PersonalTrainingRequestStatus.Pending || request.Status == PersonalTrainingRequestStatus.Scheduled)));

    public static async Task<(bool Succeeded, string Message)> TransferAsync(
        ApplicationDbContext db, int fromTrainerId, int toTrainerId, string changedByUserId, DateTime nowUtc)
    {
        if (fromTrainerId == toTrainerId) return (false, "Dersleri devretmek için başka bir antrenör seçin.");
        var from = await db.Trainers.FirstOrDefaultAsync(trainer => trainer.Id == fromTrainerId);
        var to = await db.Trainers.FirstOrDefaultAsync(trainer => trainer.Id == toTrainerId && trainer.IsActive);
        if (from is null || to is null) return (false, "Devredilecek aktif bir antrenör seçin.");

        var lessons = await db.PersonalTrainingSessions
            .Include(lesson => lesson.MemberProfile).ThenInclude(member => member.ApplicationUser)
            .Where(lesson => lesson.TrainerId == fromTrainerId && lesson.StartsAtUtc > nowUtc &&
                (lesson.Status == PersonalTrainingSessionStatus.Scheduled || lesson.Status == PersonalTrainingSessionStatus.Postponed))
            .ToListAsync();
        var classes = await db.GroupClasses
            .Where(groupClass => groupClass.TrainerId == fromTrainerId && groupClass.IsActive)
            .ToListAsync();
        var classIds = classes.Select(groupClass => groupClass.Id).ToList();
        var sessions = await db.ClassSessions.AsNoTracking()
            .Where(session => classIds.Contains(session.GroupClassId) && session.Status == ClassSessionStatus.Scheduled && session.StartsAtUtc > nowUtc)
            .Select(session => new { session.StartsAtUtc, session.GroupClass.DurationMinutes, session.GroupClass.Name })
            .ToListAsync();

        // The new trainer's own upcoming time.
        var busyLessons = await db.PersonalTrainingSessions.AsNoTracking()
            .Where(lesson => lesson.TrainerId == toTrainerId && lesson.StartsAtUtc > nowUtc.AddHours(-6) &&
                (lesson.Status == PersonalTrainingSessionStatus.Scheduled || lesson.Status == PersonalTrainingSessionStatus.Postponed))
            .Select(lesson => new { lesson.StartsAtUtc, lesson.DurationMinutes })
            .ToListAsync();
        var busySessions = await db.ClassSessions.AsNoTracking()
            .Where(session => session.GroupClass.TrainerId == toTrainerId && session.GroupClass.IsActive &&
                session.Status == ClassSessionStatus.Scheduled && session.StartsAtUtc > nowUtc.AddHours(-6))
            .Select(session => new { session.StartsAtUtc, session.GroupClass.DurationMinutes, session.GroupClass.Name })
            .ToListAsync();
        var busy = busyLessons.Select(item => (Start: item.StartsAtUtc, End: item.StartsAtUtc.AddMinutes(item.DurationMinutes), What: "birebir dersi"))
            .Concat(busySessions.Select(item => (Start: item.StartsAtUtc, End: item.StartsAtUtc.AddMinutes(item.DurationMinutes), What: $"{item.Name} grup dersi")))
            .ToList();

        var incoming = lessons.Select(lesson => (Start: lesson.StartsAtUtc, End: lesson.StartsAtUtc.AddMinutes(lesson.DurationMinutes),
                What: $"{lesson.MemberProfile.ApplicationUser.FirstName} {lesson.MemberProfile.ApplicationUser.LastName} birebir dersi"))
            .Concat(sessions.Select(session => (Start: session.StartsAtUtc, End: session.StartsAtUtc.AddMinutes(session.DurationMinutes), What: $"{session.Name} grup dersi")));
        var conflicts = incoming
            .SelectMany(item => busy.Where(other => item.Start < other.End && other.Start < item.End)
                .Select(other => $"{ClubTime.ToLocal(item.Start):dd.MM.yyyy HH:mm} {item.What}, yeni antrenörün {other.What} ile çakışıyor"))
            .Distinct()
            .ToList();
        if (conflicts.Count > 0)
        {
            return (false, $"Devir yapılmadı; {conflicts.Count} çakışma var: {string.Join("; ", conflicts.Take(3))}" +
                (conflicts.Count > 3 ? " …" : string.Empty));
        }

        var note = $"Antrenör değişti: {from.FirstName} {from.LastName} → {to.FirstName} {to.LastName}.";
        foreach (var lesson in lessons)
        {
            lesson.TrainerId = toTrainerId;
            lesson.UpdatedAtUtc = nowUtc;
            lesson.History.Add(new PersonalTrainingSessionHistory
            {
                PreviousStatus = lesson.Status, NewStatus = lesson.Status,
                PreviousStartsAtUtc = lesson.StartsAtUtc, NewStartsAtUtc = lesson.StartsAtUtc,
                Note = note, ChangedByUserId = changedByUserId, ChangedAtUtc = nowUtc
            });
        }
        foreach (var groupClass in classes) groupClass.TrainerId = toTrainerId;

        var members = await db.MemberProfiles.Where(member => member.AssignedTrainerId == fromTrainerId).ToListAsync();
        foreach (var member in members) member.AssignedTrainerId = toTrainerId;

        var requests = await db.PersonalTrainingRequests
            .Where(request => request.TrainerId == fromTrainerId &&
                (request.Status == PersonalTrainingRequestStatus.Pending || request.Status == PersonalTrainingRequestStatus.Scheduled))
            .ToListAsync();
        foreach (var request in requests) request.TrainerId = toTrainerId;

        await db.SaveChangesAsync();
        return (true, $"Devredildi — yeni antrenör: {to.FirstName} {to.LastName}. {lessons.Count} birebir ders, " +
            $"{classes.Count} grup dersi ({sessions.Count} seans), {members.Count} üye ve {requests.Count} talep aktarıldı.");
    }
}
