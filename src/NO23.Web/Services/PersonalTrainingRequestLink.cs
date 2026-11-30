using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;

namespace NO23.Web.Services;

// A scheduled one-to-one request is a real calendar lesson. Whatever happens to the lesson
// (moved, resized, completed, no-show, cancelled, auto-completed, corrected) is copied to the
// request when the change is saved, so the request lists never disagree with the calendar.
public static class PersonalTrainingRequestLink
{
    public static async Task SyncAsync(ApplicationDbContext db, CancellationToken cancellationToken)
    {
        var lessons = ChangedLessons(db);
        if (lessons.Count == 0) return;
        var ids = lessons.Keys.ToList();
        var requests = await db.PersonalTrainingRequests
            .Where(request => request.PersonalTrainingSessionId != null && ids.Contains(request.PersonalTrainingSessionId.Value))
            .ToListAsync(cancellationToken);
        Apply(requests, lessons);
    }

    public static void Sync(ApplicationDbContext db)
    {
        var lessons = ChangedLessons(db);
        if (lessons.Count == 0) return;
        var ids = lessons.Keys.ToList();
        Apply(db.PersonalTrainingRequests
            .Where(request => request.PersonalTrainingSessionId != null && ids.Contains(request.PersonalTrainingSessionId.Value))
            .ToList(), lessons);
    }

    public static void Follow(PersonalTrainingRequest request, PersonalTrainingSession lesson, DateTime now)
    {
        switch (lesson.Status)
        {
            case PersonalTrainingSessionStatus.Scheduled or PersonalTrainingSessionStatus.Postponed:
                request.Status = PersonalTrainingRequestStatus.Scheduled;
                request.ScheduledAtUtc = lesson.StartsAtUtc;
                request.CancelledAtUtc = null;
                request.CompletedAtUtc = null;
                break;
            case PersonalTrainingSessionStatus.Completed or PersonalTrainingSessionStatus.NoShow:
                request.Status = PersonalTrainingRequestStatus.Completed;
                request.CompletedAtUtc ??= now;
                request.CancelledAtUtc = null;
                break;
            case PersonalTrainingSessionStatus.Cancelled:
                request.Status = PersonalTrainingRequestStatus.Cancelled;
                request.CancelledAtUtc ??= now;
                request.CompletedAtUtc = null;
                break;
        }
        request.UpdatedAtUtc = now;
    }

    private static Dictionary<int, PersonalTrainingSession> ChangedLessons(ApplicationDbContext db)
    {
        db.ChangeTracker.DetectChanges();
        return db.ChangeTracker.Entries<PersonalTrainingSession>()
            .Where(entry => entry.State == EntityState.Modified &&
                (entry.Property(lesson => lesson.Status).IsModified || entry.Property(lesson => lesson.StartsAtUtc).IsModified))
            .ToDictionary(entry => entry.Entity.Id, entry => entry.Entity);
    }

    private static void Apply(List<PersonalTrainingRequest> requests, Dictionary<int, PersonalTrainingSession> lessons)
    {
        var now = DateTime.UtcNow;
        foreach (var request in requests)
            Follow(request, lessons[request.PersonalTrainingSessionId!.Value], now);
    }
}
