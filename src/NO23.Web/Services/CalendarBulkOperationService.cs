using System.Data;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.ViewModels.Admin;

namespace NO23.Web.Services;

public sealed class CalendarBulkOperationService(ApplicationDbContext db)
{
    public async Task<(bool Succeeded, string Message)> ApplyAsync(CalendarBulkInput input, string userId, int? trainerScope = null)
    {
        try { return await ApplyCoreAsync(input, userId, trainerScope); }
        catch (DbUpdateException) { return (false, "Dersler başka bir işlemle değişti. Takvimi yenileyip tekrar deneyin."); }
        catch (Npgsql.PostgresException exception) when (exception.SqlState is "40001" or "40P01")
        { return (false, "Dersler başka bir işlemle değişti. Takvimi yenileyip tekrar deneyin."); }
    }

    private async Task<(bool Succeeded, string Message)> ApplyCoreAsync(CalendarBulkInput input, string userId, int? trainerScope)
    {
        if (!Enum.IsDefined(input.Operation) || !Enum.IsDefined(input.Scope) ||
            (input.Day.HasValue && !Enum.IsDefined(input.Day.Value)) || string.IsNullOrWhiteSpace(userId))
            return (false, "Geçerli bir toplu işlem, kapsam ve gün seçin.");
        if (input.Operation == CalendarBulkOperation.UpdateTime && input.Time is null && input.Day is null && input.Date is null)
            return (false, "Yeni ders gününü veya saatini girin.");
        if (input.Date.HasValue && (input.Operation != CalendarBulkOperation.UpdateTime || input.Day.HasValue ||
            input.Scope != CalendarBulkScope.SelectedLessons || input.AllMemberLessons || input.PersonalIds.Length + input.GroupIds.Length != 1 ||
            input.Date.Value.Year is < 1900 or > 2100))
            return (false, "Belirli bir tarihe yalnız tek ders taşınabilir.");
        if (input.AllMemberLessons && input.Scope != CalendarBulkScope.SelectedLessons)
            return (false, "Üyenin tarih aralığı ile ders tekrarları kapsamını birlikte seçemezsiniz.");
        if (input.PersonalIds.Length + input.GroupIds.Length > 500 || input.PersonalIds.Any(id => id <= 0) || input.GroupIds.Any(id => id <= 0))
            return (false, "Bir işlemde en fazla 500 geçerli ders seçebilirsiniz.");
        if (input.AllMemberLessons && (input.MemberId is null || input.From == default || input.Until < input.From ||
            input.From.Year is < 1900 or > 2100 || input.Until > input.From.AddYears(2)))
            return (false, "Üye ve en fazla iki yıllık geçerli tarih aralığı seçin.");
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable) : null;
        var effectiveTrainerScope = trainerScope ?? input.TrainerId;
        var now = DateTime.UtcNow;
        var personalIds = input.PersonalIds.Distinct().ToArray();
        var groupIds = input.GroupIds.Distinct().ToArray();
        if (input.AllMemberLessons)
        {
            var fromUtc = ClubTime.ToUtc(input.From.ToDateTime(TimeOnly.MinValue));
            var untilUtc = ClubTime.ToUtc(input.Until.AddDays(1).ToDateTime(TimeOnly.MinValue));
            personalIds = await db.PersonalTrainingSessions.Where(item => item.MemberProfileId == input.MemberId &&
                item.Status == PersonalTrainingSessionStatus.Scheduled && item.StartsAtUtc >= fromUtc && item.StartsAtUtc < untilUtc &&
                (!effectiveTrainerScope.HasValue || item.TrainerId == effectiveTrainerScope)).Select(item => item.Id).Take(501).ToArrayAsync();
        }
        if (personalIds.Length + groupIds.Length is 0 or > 500) return (false, "İşlem yapılacak 1–500 ders seçin.");
        var personal = await LoadPersonalAsync(personalIds);
        var groups = await LoadGroupsAsync(groupIds);
        if (personal.Count != personalIds.Length || groups.Count != groupIds.Length ||
            personal.Any(item => item.Status != PersonalTrainingSessionStatus.Scheduled ||
                (effectiveTrainerScope.HasValue && item.TrainerId != effectiveTrainerScope) ||
                (input.MemberId.HasValue && item.MemberProfileId != input.MemberId)) ||
            groups.Any(item => item.Status != ClassSessionStatus.Scheduled || !item.GroupClass.IsActive ||
                (effectiveTrainerScope.HasValue && item.GroupClass.TrainerId != effectiveTrainerScope) ||
                (input.MemberId.HasValue && !item.Reservations.Any(reservation => reservation.MemberProfileId == input.MemberId && reservation.Status == ClassReservationStatus.Reserved))))
            return (false, "Yalnızca seçilen üyeye / yetkinize ait planlanmış derslerde toplu işlem yapılabilir.");

        var recurrences = new CalendarRecurrenceResolver(db);
        if (input.Scope != CalendarBulkScope.SelectedLessons || input.Operation == CalendarBulkOperation.UpdateTime)
        {
            var expandedPersonalIds = new HashSet<int>();
            var expandedGroupIds = new HashSet<int>();
            foreach (var anchor in personal)
                expandedPersonalIds.UnionWith(await recurrences.PersonalIdsAsync(anchor, input.Scope, now));
            foreach (var anchor in groups)
                expandedGroupIds.UnionWith(await recurrences.GroupIdsAsync(anchor, input.Scope, now));
            if (expandedPersonalIds.Count + expandedGroupIds.Count is 0 or > 500)
                return (false, "Seçilen kapsamda işlem yapılacak 1–500 gelecek ders bulunmalıdır. Hiçbir ders değiştirilmedi.");
            personalIds = expandedPersonalIds.ToArray();
            groupIds = expandedGroupIds.ToArray();
            personal = await LoadPersonalAsync(personalIds);
            groups = await LoadGroupsAsync(groupIds);
            // The member filter validates the selected group anchors. Their other
            // occurrences can have different participants, all of whom are affected.
            if (personal.Any(item => item.Status != PersonalTrainingSessionStatus.Scheduled ||
                    (effectiveTrainerScope.HasValue && item.TrainerId != effectiveTrainerScope) ||
                    (input.MemberId.HasValue && item.MemberProfileId != input.MemberId)) ||
                groups.Any(item => item.Status != ClassSessionStatus.Scheduled || !item.GroupClass.IsActive ||
                    (effectiveTrainerScope.HasValue && item.GroupClass.TrainerId != effectiveTrainerScope)))
                return (false, "Yalnızca yetkinize ait planlanmış derslerde toplu işlem yapılabilir.");
        }

        if (input.Operation == CalendarBulkOperation.Delete)
        {
            foreach (var session in personal)
            {
                if (session.CreditConsumed && !MemberPackageEntitlement.HasUnlimitedClassAccess(session.MemberProfile))
                {
                    if (session.LessonAccount is { } account) CategoryCreditService.Change(session.MemberProfile, account, 1, userId, "Toplu ders silme: PT hakkı iadesi.");
                    else if (session.MemberProfile.LessonPeriodId is null) session.MemberProfile.RemainingClassCredits++;
                    session.MemberProfile.UpdatedAtUtc = now;
                }
                db.PersonalTrainingSessionHistories.RemoveRange(session.History);
            }
            foreach (var session in groups)
                ClassReservationService.CancelSessionReservations(session, now, "Ders seansı toplu işlemle silindi.");
            db.ClassReservations.RemoveRange(groups.SelectMany(item => item.Reservations));
            db.ClassSessions.RemoveRange(groups);
            db.PersonalTrainingSessions.RemoveRange(personal);
        }
        else
        {
            var proposed = personal.Select(item => Slot.ForPersonal(item, AtNewSchedule(item.StartsAtUtc, input.Day, input.Time, input.Date)))
                .Concat(groups.Select(item => Slot.ForGroup(item, AtNewSchedule(item.StartsAtUtc, input.Day, input.Time, input.Date)))).ToList();
            var changesDate = input.Day.HasValue || input.Date.HasValue;
            if (proposed.Any(item => item.Start <= now)) return (false, "Yeni ders günü ve saati gelecekte olmalıdır.");
            foreach (var slot in proposed)
            {
                var members = slot.Personal is { } lesson ? new[] { lesson.MemberProfile } :
                    slot.Group!.Reservations.Where(item => item.Status == ClassReservationStatus.Reserved).Select(item => item.MemberProfile);
                if (members.Any(member => (member.MembershipStartsAtUtc.HasValue && slot.Start < member.MembershipStartsAtUtc) ||
                    (member.MembershipEndsAtUtc.HasValue && slot.End > member.MembershipEndsAtUtc)))
                    return (false, "Yeni gün ve saat, katılımcıların paket başlangıç / bitiş sınırlarının içinde olmalıdır.");
            }
            if (changesDate && await ValidateMonthlyLimitsAsync(proposed, personalIds) is { } limitError)
                return (false, limitError);
            var groupMoves = proposed.Where(x => x.Group is not null).SelectMany(x => x.Group!.Reservations
                .Where(r => r.Status == ClassReservationStatus.Reserved).Select(r => (r, x.Start))).ToList();
            if (changesDate && await CategoryScheduleGuard.GroupMovesAsync(db, groupMoves, groupIds) is { } groupLimitError)
                return (false, groupLimitError);
            var trainers = proposed.Select(item => item.TrainerId).Distinct().ToArray();
            await TrainerScheduleGuard.LockAsync(db, trainers);
            var memberIds = proposed.SelectMany(item => item.MemberIds).Distinct().ToArray();
            var min = proposed.Min(item => item.Start).AddDays(-1);
            var max = proposed.Max(item => item.End).AddDays(1);
            var otherPersonal = await db.PersonalTrainingSessions.AsNoTracking().Include(item => item.Trainer)
                .Include(item => item.MemberProfile).ThenInclude(item => item.ApplicationUser).Where(item =>
                !personalIds.Contains(item.Id) && item.Status == PersonalTrainingSessionStatus.Scheduled &&
                item.StartsAtUtc >= min && item.StartsAtUtc < max && (trainers.Contains(item.TrainerId) || memberIds.Contains(item.MemberProfileId))).ToListAsync();
            var otherGroups = await db.ClassSessions.AsNoTracking().Include(item => item.GroupClass).Include(item => item.Reservations)
                .Where(item => !groupIds.Contains(item.Id) && item.Status == ClassSessionStatus.Scheduled && item.GroupClass.IsActive &&
                    item.StartsAtUtc >= min && item.StartsAtUtc < max && (trainers.Contains(item.GroupClass.TrainerId) ||
                        item.Reservations.Any(reservation => reservation.Status == ClassReservationStatus.Reserved && memberIds.Contains(reservation.MemberProfileId))))
                .AsSplitQuery().ToListAsync();
            var duetMembers = await DuetLessons.MemberIdsAsync(db, proposed.Where(item => item.Personal is not null)
                .SelectMany(item => item.MemberIds).Concat(otherPersonal.Select(item => item.MemberProfileId)));
            Slot MarkDuet(Slot slot) => slot.Personal is null ? slot : slot with { IsDuet = duetMembers.Contains(slot.MemberIds[0]) };
            proposed = proposed.Select(MarkDuet).ToList();
            var existing = otherPersonal.Select(item => MarkDuet(Slot.ForPersonal(item, item.StartsAtUtc)))
                .Concat(otherGroups.Select(item => Slot.ForGroup(item, item.StartsAtUtc))).ToList();
            var appointments = await db.AppointmentRequests.AsNoTracking().Where(x => trainers.Contains(x.ScheduledTrainerId ?? 0) &&
                x.ScheduleStatus == AppointmentScheduleStatus.Scheduled && x.ScheduledAtUtc >= min && x.ScheduledAtUtc < max)
                .Select(x => new { x.ScheduledTrainerId, x.ScheduledAtUtc, x.DurationMinutes }).ToListAsync();
            for (var index = 0; index < proposed.Count; index++)
            {
                var slot = proposed[index];
                var clashes = existing.Concat(proposed.Take(index)).Where(other => Conflicts(slot, other)).OrderBy(other => other.Start).ToList();
                var appointment = appointments.FirstOrDefault(x => x.ScheduledTrainerId == slot.TrainerId && x.ScheduledAtUtc < slot.End &&
                    x.ScheduledAtUtc!.Value.AddMinutes(x.DurationMinutes) > slot.Start);
                var clashText = !SharesAsDuet(slot, clashes) ? DescribeClash(slot, clashes[0])
                    : appointment is not null ? CalendarConflictText.Appointment(appointment.ScheduledAtUtc!.Value, appointment.DurationMinutes)
                    : null;
                if (clashText is not null)
                    return (false, $"{ClubTime.ToLocal(slot.Start):dd.MM.yyyy HH:mm} dersi taşınamıyor: {clashText} Hiçbir ders değiştirilmedi.");
            }
            await recurrences.AssignLegacyIdentitiesAsync();
            foreach (var slot in proposed)
            {
                if (slot.Personal is { } session)
                {
                    if (session.StartsAtUtc == slot.Start) continue;
                    session.History.Add(new PersonalTrainingSessionHistory {
                        PreviousStatus = session.Status, NewStatus = PersonalTrainingSessionStatus.Postponed, PreviousStartsAtUtc = session.StartsAtUtc,
                        NewStartsAtUtc = slot.Start, ChangedByUserId = userId, Note = changesDate ? "Toplu gün / saat güncellemesi" : "Toplu saat güncellemesi"
                    });
                    session.StartsAtUtc = slot.Start;
                    session.UpdatedAtUtc = now;
                }
                else { slot.Group!.StartsAtUtc = slot.Start; slot.Group.UpdatedAtUtc = now; }
            }
        }
        await db.SaveChangesAsync();
        if (transaction is not null) await transaction.CommitAsync();
        return (true, $"{personal.Count + groups.Count} ders " + (input.Operation == CalendarBulkOperation.Delete
            ? "silindi; ders hakları korundu."
            : input.Day.HasValue || input.Date.HasValue ? "günü / saati güncellendi; ders hakları korundu." : "saati güncellendi; ders tarihleri ve hakları korundu."));
    }

    private Task<List<PersonalTrainingSession>> LoadPersonalAsync(int[] ids) => db.PersonalTrainingSessions.Include(item => item.History)
        .Include(item => item.MemberProfile).ThenInclude(item => item.MembershipPackage)
        .Include(item => item.MemberProfile).ThenInclude(item => item.ServicePackageVariant)
        .Where(item => ids.Contains(item.Id)).AsSplitQuery().ToListAsync();

    private Task<List<ClassSession>> LoadGroupsAsync(int[] ids) => db.ClassSessions.Include(item => item.GroupClass).ThenInclude(item => item.Trainer)
        .Include(item => item.Reservations).ThenInclude(item => item.MemberProfile).ThenInclude(item => item.MembershipPackage)
        .Where(item => ids.Contains(item.Id)).AsSplitQuery().ToListAsync();

    private async Task<string?> ValidateMonthlyLimitsAsync(List<Slot> proposed, int[] personalIds)
    {
        foreach (var memberSlots in proposed.Where(item => item.Personal is not null).GroupBy(item => item.Personal!.MemberProfileId))
        {
            var member = memberSlots.First().Personal!.MemberProfile;
            if (!member.LessonPeriodId.HasValue && member.ServicePackageVariant?.LessonsRenewMonthly != true) continue;
            if (memberSlots.Any(x => x.Personal!.LessonAccount is { } source && source.PeriodId != member.LessonPeriodId))
                return "Eski paket döneminin dersi yeni döneme taşınamaz.";
            var allocation = await new CategoryCreditService(db).PrepareAsync(member, false);
            if (allocation.Error is not null) return allocation.Error;
            var account = allocation.Accounts.Single(x => x.Category == LessonCategory.PersonalTraining);
            if (account.MonthlyLimit is not { } monthlyLimit) continue;
            var existing = await db.PersonalTrainingSessions.AsNoTracking().Where(item => item.MemberProfileId == member.Id &&
                !personalIds.Contains(item.Id) && item.Status != PersonalTrainingSessionStatus.Cancelled &&
                (!member.MembershipStartsAtUtc.HasValue || item.StartsAtUtc >= member.MembershipStartsAtUtc.Value))
                .Select(item => item.StartsAtUtc).ToListAsync();
            foreach (var month in memberSlots.GroupBy(item => (ClubTime.ToLocal(item.Start).Year, ClubTime.ToLocal(item.Start).Month)))
                if (existing.Count(start => (ClubTime.ToLocal(start).Year, ClubTime.ToLocal(start).Month) == month.Key) + month.Count() > monthlyLimit)
                    return $"{month.Key.Month:00}.{month.Key.Year} ayında paket en fazla {monthlyLimit} birebir ders içeriyor. Hiçbir ders değiştirilmedi.";
        }
        return null;
    }

    private static DateTime AtNewSchedule(DateTime start, DayOfWeek? day, TimeOnly? time, DateOnly? newDate)
    {
        var local = ClubTime.ToLocal(start);
        var date = newDate?.ToDateTime(TimeOnly.MinValue) ??
            (day.HasValue ? ClubTime.Monday(local).AddDays(((int)day.Value + 6) % 7) : local.Date);
        return ClubTime.ToUtc(date.Add(time?.ToTimeSpan() ?? local.TimeOfDay));
    }
    // What a moved lesson runs into: the trainer's other lesson, or a participant's own lesson.
    private static string DescribeClash(Slot slot, Slot other)
    {
        var sharedMember = other.MemberIds.Intersect(slot.MemberIds).Any();
        if (other.Personal is { } personal)
        {
            var memberName = personal.MemberProfile?.ApplicationUser is { } user ? $"{user.FirstName} {user.LastName}" : null;
            var trainerName = personal.Trainer is { } trainer ? $"{trainer.FirstName} {trainer.LastName}" : null;
            if (!sharedMember)
                return slot.Personal is null
                    ? CalendarConflictText.TrainerLesson(other.Start, other.Duration, memberName)
                    : $"{CalendarConflictText.TrainerLesson(other.Start, other.Duration, memberName)} {DuetLessons.SharingRule(slot.IsDuet)}";
            return slot.Group is null || memberName is null
                ? CalendarConflictText.MemberLesson(other.Start, other.Duration, trainerName)
                : $"{memberName}: {CalendarConflictText.MemberLesson(other.Start, other.Duration, trainerName)}";
        }
        var className = other.Group?.GroupClass?.Name;
        return other.TrainerId == slot.TrainerId
            ? CalendarConflictText.TrainerGroupClass(other.Start, other.Duration, className)
            : CalendarConflictText.MemberGroupClass(other.Start, other.Duration, className);
    }
    private static bool Conflicts(Slot first, Slot second) => first.Start < second.End && second.Start < first.End &&
        (first.TrainerId == second.TrainerId || first.MemberIds.Intersect(second.MemberIds).Any());
    // No clash, or only the trainer's one-to-one lessons with other DÜET members in the exact same slot.
    private static bool SharesAsDuet(Slot slot, IReadOnlyCollection<Slot> clashes) =>
        clashes.Count == 0 ||
        (slot.Personal is not null &&
            clashes.All(other => other.Personal is not null && other.TrainerId == slot.TrainerId &&
                !other.MemberIds.Intersect(slot.MemberIds).Any()) &&
            DuetLessons.CanShareTrainer(slot.AsDuetLesson(), clashes.Select(other => other.AsDuetLesson()).ToList()));
    private sealed record Slot(DateTime Start, int Duration, int TrainerId, int[] MemberIds, PersonalTrainingSession? Personal, ClassSession? Group)
    {
        public bool IsDuet { get; init; }
        public DuetLessons.Lesson AsDuetLesson() => new(MemberIds.FirstOrDefault(), Start, Duration, IsDuet);
        public DateTime End => Start.AddMinutes(Duration);
        public static Slot ForPersonal(PersonalTrainingSession item, DateTime start) => new(start, item.DurationMinutes, item.TrainerId, [item.MemberProfileId], item, null);
        public static Slot ForGroup(ClassSession item, DateTime start) => new(start, item.GroupClass.DurationMinutes, item.GroupClass.TrainerId,
            item.Reservations.Where(reservation => reservation.Status == ClassReservationStatus.Reserved).Select(reservation => reservation.MemberProfileId).Distinct().ToArray(), null, item);
    }
}
