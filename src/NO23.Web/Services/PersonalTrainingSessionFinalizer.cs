using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;

namespace NO23.Web.Services;

internal static class PersonalTrainingSessionFinalizer
{
    public static void Apply(PersonalTrainingSession session, PersonalTrainingSessionStatus status,
        string changedByUserId, string? note, DateTime now)
    {
        if (session.Status != PersonalTrainingSessionStatus.Scheduled ||
            status is not (PersonalTrainingSessionStatus.Completed or PersonalTrainingSessionStatus.Cancelled or PersonalTrainingSessionStatus.NoShow))
            throw new InvalidOperationException("Yalnızca planlanmış bir ders sonuçlandırılabilir.");

        var member = session.MemberProfile;
        var unlimited = MemberPackageEntitlement.HasUnlimitedClassAccess(member);
        if (status == PersonalTrainingSessionStatus.Cancelled)
        {
            if (session.CreditConsumed && session.LessonAccount is { } refundAccount)
                CategoryCreditService.Change(member, refundAccount, 1, changedByUserId, "Birebir iptal: aynı kategoriye hak iadesi.");
            else if (session.CreditConsumed && member.LessonPeriodId is null && !unlimited) member.RemainingClassCredits++;
            session.CreditConsumed = false;
        }
        else if (!session.CreditConsumed)
        {
            if (session.LessonAccount is null && member.LessonPeriodId.HasValue)
                throw new InvalidOperationException("Birebir dersin kaynak hak hesabı doğrulanmalı.");
            if (session.LessonAccount is { } account)
                CategoryCreditService.Change(member, account, -1, changedByUserId, "Birebir tamamlandı / katılmadı.");
            else if (member.LessonPeriodId is null && !unlimited) member.RemainingClassCredits--;
            session.CreditConsumed = true;
        }

        member.UpdatedAtUtc = now;
        session.Status = status;
        session.UpdatedAtUtc = now;
        session.History.Add(new PersonalTrainingSessionHistory
        {
            PreviousStatus = PersonalTrainingSessionStatus.Scheduled,
            NewStatus = status,
            PreviousStartsAtUtc = session.StartsAtUtc,
            NewStartsAtUtc = session.StartsAtUtc,
            ChangedByUserId = changedByUserId,
            Note = note?.Trim(),
            ChangedAtUtc = now
        });
    }

    public static bool CanCorrect(PersonalTrainingSessionStatus current, PersonalTrainingSessionStatus next) =>
        current is PersonalTrainingSessionStatus.Completed or PersonalTrainingSessionStatus.NoShow &&
        next is PersonalTrainingSessionStatus.Completed or PersonalTrainingSessionStatus.NoShow or PersonalTrainingSessionStatus.Cancelled &&
        current != next;

    // Fixes the result of a finished lesson, e.g. one completed automatically that did not take place.
    // Completed and "did not come" both use a credit; cancelling gives the credit back.
    public static void Correct(PersonalTrainingSession session, PersonalTrainingSessionStatus status,
        string changedByUserId, string? note, DateTime now)
    {
        if (!CanCorrect(session.Status, status))
            throw new InvalidOperationException("Yalnızca tamamlanan veya katılmadı olarak işaretlenen ders düzeltilebilir.");

        var member = session.MemberProfile;
        if (status == PersonalTrainingSessionStatus.Cancelled && session.CreditConsumed)
        {
            if (session.LessonAccount is { } refundAccount)
                CategoryCreditService.Change(member, refundAccount, 1, changedByUserId, "Birebir sonuç düzeltmesi: ders iptal sayıldı, hak iade edildi.");
            else if (member.LessonPeriodId is null && !MemberPackageEntitlement.HasUnlimitedClassAccess(member))
                member.RemainingClassCredits++;
            session.CreditConsumed = false;
        }

        var previous = session.Status;
        member.UpdatedAtUtc = now;
        session.Status = status;
        session.UpdatedAtUtc = now;
        session.History.Add(new PersonalTrainingSessionHistory
        {
            PreviousStatus = previous,
            NewStatus = status,
            PreviousStartsAtUtc = session.StartsAtUtc,
            NewStartsAtUtc = session.StartsAtUtc,
            ChangedByUserId = changedByUserId,
            Note = note?.Trim(),
            ChangedAtUtc = now
        });
    }
}
