using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.ViewModels.Member;

namespace NO23.Web.Services;

public class PersonalTrainingRequestService(ApplicationDbContext dbContext, IClubClock clock)
{
    private readonly PersonalTrainingCalendarService calendar = new(dbContext);

    public static readonly IReadOnlyList<string> PreferredTimeWindows =
    [
        "09:00 - 12:00",
        "12:00 - 16:00",
        "16:00 - 20:00"
    ];

    public async Task<PersonalTrainingRequestResult> CreateAsync(
        string userId,
        PersonalTrainingRequestInputViewModel model)
    {
        if (!PreferredTimeWindows.Contains(model.PreferredTimeWindow))
        {
            return PersonalTrainingRequestResult.Fail("Geçerli bir saat aralığı seçmelisin.");
        }

        if (model.PreferredDate < clock.TodayDate)
        {
            return PersonalTrainingRequestResult.Fail("Geçmiş tarihli birebir talep oluşturulamaz.");
        }

        var profile = await dbContext.MemberProfiles
            .Include(member => member.MembershipPackage)
            .Include(member => member.LessonAccounts)
            .Include(member => member.ServicePackageVariant)
            .Include(member => member.MembershipPackageOption)
            .FirstOrDefaultAsync(member => member.ApplicationUserId == userId);

        if (profile is null)
        {
            return PersonalTrainingRequestResult.Fail("Üye profili bulunamadı.");
        }
        if (profile.MembershipActivationPending) return PersonalTrainingRequestResult.Fail("Paket ödemesi bekleniyor.");

        // The lesson must fit in the package, otherwise the trainer could never plan it.
        if (profile.MembershipEndsAtUtc is { } endsAtUtc &&
            model.PreferredDate > DateOnly.FromDateTime(ClubTime.ToLocal(endsAtUtc)))
        {
            return PersonalTrainingRequestResult.Fail(
                $"Paketin {ClubTime.ToLocal(endsAtUtc):dd.MM.yyyy} tarihinde bitiyor; bu tarihe kadar bir gün seçmelisin.");
        }

        if (!MemberPackageEntitlement.IncludesPersonalTraining(profile))
        {
            return PersonalTrainingRequestResult.Fail(
                "Üyelik paketin birebir antrenman desteği içermiyor.");
        }

        var trainerExists = await dbContext.Trainers
            .AnyAsync(trainer => trainer.Id == model.TrainerId && trainer.IsActive);

        if (!trainerExists)
        {
            return PersonalTrainingRequestResult.Fail("Geçerli bir eğitmen seçmelisin.");
        }

        var hasActiveRequest = await dbContext.PersonalTrainingRequests
            .AnyAsync(request =>
                request.MemberProfileId == profile.Id &&
                request.TrainerId == model.TrainerId &&
                (
                    request.Status == PersonalTrainingRequestStatus.Pending ||
                    request.Status == PersonalTrainingRequestStatus.Scheduled
                ));

        if (hasActiveRequest)
        {
            return PersonalTrainingRequestResult.Fail(
                "Bu eğitmenle zaten devam eden bir birebir sürecin var. " +
                "Yeni talep oluşturmadan önce mevcut sürecin tamamlanmalı veya iptal edilmelidir.");
        }

        var conversationExists =
        await dbContext.TrainerConversations
            .AnyAsync(conversation =>
                conversation.MemberProfileId == profile.Id &&
                conversation.TrainerId == model.TrainerId);

        if (!conversationExists)
        {
            dbContext.TrainerConversations.Add(
                new TrainerConversation
                {
                    MemberProfileId = profile.Id,
                    TrainerId = model.TrainerId
                });
        }

        var request =
        new PersonalTrainingRequest
        {
            MemberProfileId = profile.Id,

            TrainerId = model.TrainerId,

            PreferredDate = model.PreferredDate,

            PreferredTimeWindow = model.PreferredTimeWindow,

            GoalNote = model.GoalNote?.Trim()
        };

        dbContext.PersonalTrainingRequests.Add(request);

        await dbContext.SaveChangesAsync();

        return PersonalTrainingRequestResult.Ok(request.Id);
    }

    // Length of the calendar lesson a scheduled request becomes; the calendar can change it later.
    public const int LessonMinutes = 50;

    // Members cancel a planned one-to-one lesson themselves up to this long before it starts.
    public static readonly TimeSpan MemberCancellationWindow = TimeSpan.FromHours(24);

    public async Task<PersonalTrainingRequestResult> CancelByMemberAsync(
        string userId,
        int requestId)
    {
        var request = await dbContext.PersonalTrainingRequests
            .Include(item => item.MemberProfile)
            .Include(item => item.PersonalTrainingSession)
            .FirstOrDefaultAsync(item =>
                item.Id == requestId &&
                item.MemberProfile.ApplicationUserId == userId);

        if (request is null)
        {
            return PersonalTrainingRequestResult.Fail("Birebir talep bulunamadı.");
        }

        var nowUtc = DateTime.UtcNow;

        if (request.Status == PersonalTrainingRequestStatus.Scheduled)
        {
            if (request.ScheduledAtUtc is null)
            {
                return PersonalTrainingRequestResult.Fail(
                    "Planlanmış randevunun tarih bilgisi bulunamadı.");
            }

            if (request.ScheduledAtUtc <= nowUtc)
            {
                return PersonalTrainingRequestResult.Fail(
                    "Başlamış veya zamanı geçmiş birebir randevu iptal edilemez.");
            }

            // The trainer keeps that hour for the member, so a late cancellation goes through the trainer
            // or the club (they can still cancel it from the calendar).
            if (request.ScheduledAtUtc - nowUtc < MemberCancellationWindow)
            {
                return PersonalTrainingRequestResult.Fail(
                    $"Birebir dersi en geç {MemberCancellationWindow.TotalHours:0} saat önce iptal edebilirsin. " +
                    "Daha yakın bir iptal için eğitmeninle veya kulüple iletişime geç.");
            }

            // The planned lesson leaves the calendar too; its credit was not used yet.
            if (request.PersonalTrainingSession is { Status: PersonalTrainingSessionStatus.Scheduled } lesson)
            {
                var cancelled = await calendar.ChangeStatusAsync(lesson.TrainerId, lesson.Id,
                    PersonalTrainingSessionStatus.Cancelled, null, userId, "Üye birebir talebini iptal etti.");
                return cancelled.Succeeded
                    ? PersonalTrainingRequestResult.Ok(request.Id)
                    : PersonalTrainingRequestResult.Fail(cancelled.Message);
            }
        }
        else if (request.Status != PersonalTrainingRequestStatus.Pending)
        {
            return PersonalTrainingRequestResult.Fail(
                "Bu birebir talep artık iptal edilemez.");
        }

        request.Status = PersonalTrainingRequestStatus.Cancelled;
        request.CancelledAtUtc = nowUtc;
        request.UpdatedAtUtc = nowUtc;

        await dbContext.SaveChangesAsync();

        return PersonalTrainingRequestResult.Ok(request.Id);
    }

    public async Task<PersonalTrainingRequestResult> UpdateByTrainerAsync(
        string trainerUserId,
        int requestId,
        PersonalTrainingRequestStatus status,
        DateTime? scheduledAtLocal,
        string? trainerNote)
    {
        if (status is not PersonalTrainingRequestStatus.Scheduled
            and not PersonalTrainingRequestStatus.Rejected)
        {
            return PersonalTrainingRequestResult.Fail(
                "Eğitmen yalnızca talebi planlayabilir veya reddedebilir.");
        }

        var request = await dbContext.PersonalTrainingRequests
            .Include(item => item.Trainer)
            .FirstOrDefaultAsync(item =>
                item.Id == requestId &&
                item.Trainer.ApplicationUserId == trainerUserId);

        if (request is null)
        {
            return PersonalTrainingRequestResult.Fail(
                "Birebir talep bulunamadı.");
        }

        if (request.Status != PersonalTrainingRequestStatus.Pending)
        {
            return PersonalTrainingRequestResult.Fail(
                "Yalnızca bekleyen birebir talepler yönetilebilir.");
        }

        if (status == PersonalTrainingRequestStatus.Scheduled)
        {
            if (!request.Trainer.IsActive)
            {
                return PersonalTrainingRequestResult.Fail(
                    "Pasif eğitmen için yeni birebir randevu planlanamaz.");
            }

            if (scheduledAtLocal is null)
            {
                return PersonalTrainingRequestResult.Fail(
                    "Randevuyu planlamak için kesin tarih ve saat girmelisin.");
            }

            // The trainer enters club time (Istanbul), whatever time zone the server runs in.
            return await PlanLessonAsync(request, ClubTime.ToUtc(scheduledAtLocal.Value),
                linked => linked.TrainerNote = trainerNote?.Trim());
        }

        request.ScheduledAtUtc = null;
        request.Status = status;
        request.TrainerNote = trainerNote?.Trim();
        request.UpdatedAtUtc = DateTime.UtcNow;

        await dbContext.SaveChangesAsync();

        return PersonalTrainingRequestResult.Ok(request.Id);
    }

    public async Task<PersonalTrainingRequestResult> UpdateByAdminAsync(
        int requestId,
        PersonalTrainingRequestStatus status,
        DateTime? scheduledAtLocal,
        string? adminNote,
        string changedByUserId = "admin")
    {
        var request = await dbContext.PersonalTrainingRequests
            .Include(item => item.Trainer)
            .Include(item => item.PersonalTrainingSession)
            .FirstOrDefaultAsync(item => item.Id == requestId);

        if (request is null)
        {
            return PersonalTrainingRequestResult.Fail("Birebir talep bulunamadı.");
        }

        var nowUtc = DateTime.UtcNow;
        // The admin enters club time (Istanbul), whatever time zone the server runs in.
        var scheduledAtUtc = scheduledAtLocal.HasValue
            ? ClubTime.ToUtc(scheduledAtLocal.Value)
            : (DateTime?)null;
        var lesson = request.PersonalTrainingSession;

        switch (status)
        {
            case PersonalTrainingRequestStatus.Scheduled:
                if (request.Status is PersonalTrainingRequestStatus.Rejected or
                    PersonalTrainingRequestStatus.Cancelled or
                    PersonalTrainingRequestStatus.Completed)
                {
                    return PersonalTrainingRequestResult.Fail(
                        "Reddedilmiş, iptal edilmiş veya tamamlanmış talepler yeniden planlanamaz.");
                }

                if (!request.Trainer.IsActive && request.Status != PersonalTrainingRequestStatus.Scheduled)
                {
                    return PersonalTrainingRequestResult.Fail(
                        "Pasif eğitmen için yeni birebir randevu planlanamaz.");
                }

                if (scheduledAtUtc is null)
                {
                    return PersonalTrainingRequestResult.Fail("Kesin randevu tarihi zorunludur.");
                }

                if (scheduledAtUtc <= nowUtc)
                {
                    return PersonalTrainingRequestResult.Fail(
                        "Kesin randevu tarihi geçmişte olamaz.");
                }

                // Not in the calendar yet (new request, or one planned before requests became lessons).
                if (lesson is null)
                {
                    return await PlanLessonAsync(request, scheduledAtUtc.Value,
                        linked => linked.AdminNote = adminNote?.Trim());
                }

                // Already a lesson: a new time moves the lesson the same way the calendar does.
                if (lesson.StartsAtUtc != scheduledAtUtc)
                {
                    var moved = await calendar.ChangeStatusAsync(lesson.TrainerId, lesson.Id,
                        PersonalTrainingSessionStatus.Postponed, scheduledAtUtc, changedByUserId,
                        "Birebir talebinden yeni saate taşındı.");
                    if (!moved.Succeeded) return PersonalTrainingRequestResult.Fail(moved.Message);
                }

                return await SaveAdminNoteAsync(request, adminNote, nowUtc);

            case PersonalTrainingRequestStatus.Cancelled when lesson is not null:
                if (request.Status != PersonalTrainingRequestStatus.Scheduled)
                {
                    return PersonalTrainingRequestResult.Fail(
                        "Bu talep durumu iptal işlemine uygun değil.");
                }

                var cancelled = await calendar.ChangeStatusAsync(lesson.TrainerId, lesson.Id,
                    PersonalTrainingSessionStatus.Cancelled, null, changedByUserId, adminNote);
                return cancelled.Succeeded
                    ? await SaveAdminNoteAsync(request, adminNote, nowUtc)
                    : PersonalTrainingRequestResult.Fail(cancelled.Message);

            // Completing the lesson uses one of the member's credits, as in the calendar.
            case PersonalTrainingRequestStatus.Completed when lesson is not null:
                if (request.Status != PersonalTrainingRequestStatus.Scheduled)
                {
                    return PersonalTrainingRequestResult.Fail(
                        "Yalnızca planlanmış birebir randevular tamamlanabilir.");
                }

                var completed = await calendar.ChangeStatusAsync(lesson.TrainerId, lesson.Id,
                    PersonalTrainingSessionStatus.Completed, null, changedByUserId, adminNote);
                return completed.Succeeded
                    ? await SaveAdminNoteAsync(request, adminNote, nowUtc)
                    : PersonalTrainingRequestResult.Fail(completed.Message);

            case PersonalTrainingRequestStatus.Rejected:
                if (request.Status != PersonalTrainingRequestStatus.Pending)
                {
                    return PersonalTrainingRequestResult.Fail(
                        "Yalnızca bekleyen talepler reddedilebilir.");
                }

                request.ScheduledAtUtc = null;
                request.CancelledAtUtc = null;
                request.CompletedAtUtc = null;
                break;

            case PersonalTrainingRequestStatus.Cancelled:
                if (request.Status is PersonalTrainingRequestStatus.Rejected or
                    PersonalTrainingRequestStatus.Cancelled or
                    PersonalTrainingRequestStatus.Completed)
                {
                    return PersonalTrainingRequestResult.Fail(
                        "Bu talep durumu iptal işlemine uygun değil.");
                }

                request.CancelledAtUtc ??= nowUtc;
                request.CompletedAtUtc = null;
                break;

            // Only requests planned before they became calendar lessons get here.
            case PersonalTrainingRequestStatus.Completed:
                if (request.Status != PersonalTrainingRequestStatus.Scheduled)
                {
                    return PersonalTrainingRequestResult.Fail(
                        "Yalnızca planlanmış birebir randevular tamamlanabilir.");
                }

                request.CompletedAtUtc = nowUtc;
                break;

            case PersonalTrainingRequestStatus.Pending:
                if (request.Status != PersonalTrainingRequestStatus.Pending)
                {
                    return PersonalTrainingRequestResult.Fail(
                        "İşleme alınmış talepler yeniden beklemeye alınamaz.");
                }

                request.ScheduledAtUtc = null;
                request.CancelledAtUtc = null;
                request.CompletedAtUtc = null;
                break;

            default:
                return PersonalTrainingRequestResult.Fail("Geçerli bir durum seçmelisin.");
        }

        request.Status = status;
        request.AdminNote = adminNote?.Trim();
        request.UpdatedAtUtc = nowUtc;

        await dbContext.SaveChangesAsync();
        return PersonalTrainingRequestResult.Ok(request.Id);
    }

    // Planning a request puts a real lesson in the calendar: the member's credit, package dates and
    // the trainer's other lessons are checked exactly as for a lesson added in the calendar.
    private async Task<PersonalTrainingRequestResult> PlanLessonAsync(PersonalTrainingRequest request,
        DateTime startsAtUtc, Action<PersonalTrainingRequest> setNote)
    {
        if (startsAtUtc <= DateTime.UtcNow)
        {
            return PersonalTrainingRequestResult.Fail("Kesin randevu tarihi geçmişte olamaz.");
        }

        var created = await calendar.CreateFromRequestAsync(request, startsAtUtc, LessonMinutes, lesson =>
        {
            request.PersonalTrainingSession = lesson;
            PersonalTrainingRequestLink.Follow(request, lesson, DateTime.UtcNow);
            setNote(request);
        });

        return created.Succeeded
            ? PersonalTrainingRequestResult.Ok(request.Id)
            : PersonalTrainingRequestResult.Fail(created.Message);
    }

    private async Task<PersonalTrainingRequestResult> SaveAdminNoteAsync(PersonalTrainingRequest request,
        string? adminNote, DateTime nowUtc)
    {
        request.AdminNote = adminNote?.Trim();
        request.UpdatedAtUtc = nowUtc;
        await dbContext.SaveChangesAsync();
        return PersonalTrainingRequestResult.Ok(request.Id);
    }
}

public record PersonalTrainingRequestResult(
    bool Succeeded,
    string? ErrorMessage,
    int? RequestId = null)
{
    public static PersonalTrainingRequestResult Ok(
        int? requestId = null)
    {
        return new PersonalTrainingRequestResult(
            true,
            null,
            requestId);
    }

    public static PersonalTrainingRequestResult Fail(
        string message)
    {
        return new PersonalTrainingRequestResult(
            false,
            message);
    }
}
