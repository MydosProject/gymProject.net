using System.Data;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Extensions;

namespace NO23.Web.Services;

public class ClassReservationService(ApplicationDbContext dbContext)
{
    public static int CancelSessionReservations(ClassSession session, DateTime nowUtc, string reason)
    {
        var count = 0;
        foreach (var reservation in session.Reservations.Where(item => item.Status == ClassReservationStatus.Reserved))
        {
            reservation.Status = ClassReservationStatus.Cancelled;
            reservation.CancelledAtUtc = nowUtc;
            reservation.CancellationReason = reason;
            CategoryCreditService.Refund(reservation, "system:session-cancellation", reason);
            reservation.MemberProfile.UpdatedAtUtc = nowUtc;
            count++;
        }
        return count;
    }

    private static readonly TimeSpan CancellationWindow = TimeSpan.FromHours(2);

    // byStaff: an admin adds the member, so messages speak about the member instead of to them.
    public Task<ReservationResult> ReserveAsync(string userId, int classSessionId, bool byStaff = false) =>
        RunAsync(() => ReserveCoreAsync(userId, classSessionId, byStaff));

    private async Task<ReservationResult> ReserveCoreAsync(string userId, int classSessionId, bool byStaff)
    {
        var profile = await dbContext.MemberProfiles
            .Include(member => member.MembershipPackage)
            .Include(member => member.ServicePackageVariant)
            .FirstOrDefaultAsync(member => member.ApplicationUserId == userId);

        if (profile is null)
        {
            return ReservationResult.Fail("Üye profili bulunamadı.");
        }
        await MemberCreditGuard.LockAsync(dbContext, profile.Id);
        if (dbContext.Database.IsRelational())
            await dbContext.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"ClassSessions\" SET \"UpdatedAtUtc\" = \"UpdatedAtUtc\" WHERE \"Id\" = {classSessionId}");

        if (!MemberPackageEntitlement.IsActive(profile, DateTime.UtcNow))
            return ReservationResult.Fail(byStaff
                ? "Üyenin üyeliği sona ermiş. Derse eklemek için önce paketini yenileyin."
                : "Üyeliğin sona ermiş. Yeni paket satın alarak ders rezervasyonu yapabilirsin.");

        var session = await dbContext.ClassSessions
            .Include(classSession => classSession.GroupClass)
            .Include(classSession => classSession.Reservations)
            .FirstOrDefaultAsync(classSession => classSession.Id == classSessionId);

        if (session is null)
        {
            return ReservationResult.Fail("Ders programı bulunamadı.");
        }

        if (profile.MembershipStartsAtUtc is { } starts && session.StartsAtUtc < starts)
            return ReservationResult.Fail(byStaff
                ? "Bu ders, üyenin paket başlangıç tarihinden önce."
                : "Bu ders, paketinin başlangıç tarihinden önce. Paket dönemi içinden bir ders seçebilirsin.");

        if (!MemberPackageEntitlement.IsActive(profile, session.StartsAtUtc))
            return ReservationResult.Fail(byStaff ? "Bu ders tarihinde üyenin üyeliği aktif olmayacak." : "Bu ders tarihinde üyeliğin aktif olmayacak.");

        if (!ClassSessionLifecycle.IsReservationOpen(
                session.Status,
                session.StartsAtUtc,
                DateTime.UtcNow,
                session.GroupClass.IsActive))
        {
            return ReservationResult.Fail("Bu ders için rezervasyon alınamaz.");
        }

        var existingReservation = await dbContext.ClassReservations
            .FirstOrDefaultAsync(reservation =>
                reservation.ClassSessionId == classSessionId &&
                reservation.MemberProfileId == profile.Id);

        if (existingReservation?.Status == ClassReservationStatus.Reserved)
        {
            return ReservationResult.Fail(byStaff ? "Üye bu derse zaten kayıtlı." : "Bu derse zaten rezervasyonun var.");
        }

        // The member cannot be in two places: no one-to-one lesson or other group booking in the same slot.
        var sessionEnd = session.StartsAtUtc.AddMinutes(session.GroupClass.DurationMinutes);
        var lesson = await dbContext.PersonalTrainingSessions.AsNoTracking()
            .Where(item => item.MemberProfileId == profile.Id && item.Status == PersonalTrainingSessionStatus.Scheduled &&
                item.StartsAtUtc < sessionEnd && item.StartsAtUtc.AddMinutes(item.DurationMinutes) > session.StartsAtUtc)
            .OrderBy(item => item.StartsAtUtc)
            .Select(item => new { item.StartsAtUtc, item.DurationMinutes, TrainerName = item.Trainer.FirstName + " " + item.Trainer.LastName })
            .FirstOrDefaultAsync();
        if (lesson is not null)
            return ReservationResult.Fail(byStaff
                ? CalendarConflictText.MemberLesson(lesson.StartsAtUtc, lesson.DurationMinutes, lesson.TrainerName)
                : $"{CalendarConflictText.Span(lesson.StartsAtUtc, lesson.DurationMinutes)} arasında {lesson.TrainerName.Trim()} ile birebir dersin var.");
        var booking = (await MemberGroupBookings.ListAsync(dbContext, profile.Id, session.StartsAtUtc, sessionEnd, session.Id)).FirstOrDefault();
        if (booking is not null)
            return ReservationResult.Fail(byStaff
                ? CalendarConflictText.MemberGroupBooking(booking.StartsAtUtc, booking.DurationMinutes, booking.ClassName)
                : $"{CalendarConflictText.Span(booking.StartsAtUtc, booking.DurationMinutes)} arasında \"{booking.ClassName}\" dersine rezervasyonun var.");

        var activeReservationCount = session.Reservations.Count(reservation =>
            reservation.Status == ClassReservationStatus.Reserved);
        var capacity = session.CapacityOverride ?? session.GroupClass.Capacity;

        if (activeReservationCount >= capacity)
        {
            return ReservationResult.Fail("Ders kontenjanı dolu.");
        }

        if (!Enum.IsDefined(session.GroupClass.CreditCategory) || session.GroupClass.CreditCategory == LessonCategory.PersonalTraining)
            return ReservationResult.Fail("Grup dersinin hak kategorisi yönetici tarafından düzeltilmeli.");
        var creditService = new CategoryCreditService(dbContext);
        var allocation = await creditService.PrepareAsync(profile, true);
        if (allocation.Error is not null) return ReservationResult.Fail(byStaff ? $"Üye derse eklenemiyor: {allocation.Error}" : allocation.Error);
        var account = allocation.Accounts.Single(x => x.Category == session.GroupClass.CreditCategory);
        if (!account.IsUnlimited && account.Remaining <= 0)
            return ReservationResult.Fail(byStaff
                ? $"Üyenin {session.GroupClass.CreditCategory.GetDisplayName()} ders hakkı bulunmuyor. Başka kategorinin hakkı kullanılamaz."
                : $"{session.GroupClass.CreditCategory.GetDisplayName()} ders hakkın bulunmuyor. Başka kategorinin hakkı kullanılamaz.");
        if (account.MonthlyLimit is { } monthlyLimit)
        {
            var local = ClubTime.ToLocal(session.StartsAtUtc);
            var monthStart = ClubTime.ToUtc(new DateTime(local.Year, local.Month, 1));
            var monthEnd = ClubTime.ToUtc(new DateTime(local.Year, local.Month, 1).AddMonths(1));
            var count = await dbContext.ClassReservations.CountAsync(x => x.MemberProfileId == profile.Id && x.Status == ClassReservationStatus.Reserved &&
                x.ClassSession.Status != ClassSessionStatus.Cancelled &&
                ((x.LessonAccount != null && x.LessonAccount.PeriodId == account.PeriodId && x.LessonAccount.Category == account.Category) ||
                 (x.LessonAccountId == null && x.ClassSession.GroupClass.CreditCategory == account.Category)) &&
                x.ClassSession.StartsAtUtc >= monthStart && x.ClassSession.StartsAtUtc < monthEnd &&
                (!profile.MembershipStartsAtUtc.HasValue || x.ClassSession.StartsAtUtc >= profile.MembershipStartsAtUtc) &&
                (!profile.MembershipEndsAtUtc.HasValue || x.ClassSession.StartsAtUtc < profile.MembershipEndsAtUtc));
            if (count >= monthlyLimit) return ReservationResult.Fail(byStaff
                ? $"Üyenin {session.GroupClass.CreditCategory.GetDisplayName()} aylık ders sınırı dolu."
                : "Bu kategorinin aylık ders sınırı dolu.");
        }

        if (existingReservation is null)
        {
            existingReservation = new ClassReservation
            {
                ClassSessionId = classSessionId,
                MemberProfileId = profile.Id
            };
            dbContext.ClassReservations.Add(existingReservation);
        }
        else
        {
            existingReservation.Status = ClassReservationStatus.Reserved;
            existingReservation.ReservedAtUtc = DateTime.UtcNow;
            existingReservation.CancelledAtUtc = null;
            existingReservation.CancellationReason = null;
        }

        existingReservation.LessonAccount = account;
        CategoryCreditService.Change(profile, account, -1, userId, $"Grup rezervasyonu: seans #{classSessionId}");

        profile.UpdatedAtUtc = DateTime.UtcNow;

        await dbContext.SaveChangesAsync();
        return ReservationResult.Ok();
    }

    public Task<ReservationResult> CancelAsync(string userId, int reservationId) => RunAsync(() => CancelCoreAsync(userId, reservationId));

    private async Task<ReservationResult> CancelCoreAsync(string userId, int reservationId)
    {
        var reservation = await dbContext.ClassReservations
            .Include(item => item.MemberProfile)
            .ThenInclude(profile => profile.MembershipPackage)
            .Include(item => item.ClassSession)
            .FirstOrDefaultAsync(item =>
                item.Id == reservationId &&
                item.MemberProfile.ApplicationUserId == userId);

        if (reservation is null)
        {
            return ReservationResult.Fail("Rezervasyon bulunamadı.");
        }
        await MemberCreditGuard.LockAsync(dbContext, reservation.MemberProfileId);

        if (reservation.Status != ClassReservationStatus.Reserved)
        {
            return ReservationResult.Fail("Bu rezervasyon zaten aktif değil.");
        }

        if (reservation.ClassSession.StartsAtUtc - DateTime.UtcNow < CancellationWindow)
        {
            return ReservationResult.Fail("Rezervasyon iptali ders başlangıcından 2 saat öncesine kadar yapılabilir.");
        }

        reservation.Status = ClassReservationStatus.Cancelled;
        reservation.CancelledAtUtc = DateTime.UtcNow;
        reservation.CancellationReason = "Member cancellation";

        CategoryCreditService.Refund(reservation, userId, "Üye grup rezervasyonunu iptal etti.");

        reservation.MemberProfile.UpdatedAtUtc = DateTime.UtcNow;

        await dbContext.SaveChangesAsync();
        return ReservationResult.Ok();
    }

    public Task<ReservationResult> CancelByAdminAsync(int classSessionId, int reservationId) =>
        RunAsync(() => CancelByAdminCoreAsync(classSessionId, reservationId));

    private async Task<ReservationResult> CancelByAdminCoreAsync(
        int classSessionId,
        int reservationId)
    {
        var reservation = await dbContext.ClassReservations
            .Include(item => item.MemberProfile)
            .ThenInclude(profile => profile.MembershipPackage)
            .FirstOrDefaultAsync(item =>
                item.Id == reservationId &&
                item.ClassSessionId == classSessionId);

        if (reservation is null)
        {
            return ReservationResult.Fail("Rezervasyon bulunamadı.");
        }
        await MemberCreditGuard.LockAsync(dbContext, reservation.MemberProfileId);

        if (reservation.Status != ClassReservationStatus.Reserved)
        {
            return ReservationResult.Fail("Bu rezervasyon zaten aktif değil.");
        }

        var nowUtc = DateTime.UtcNow;
        reservation.Status = ClassReservationStatus.Cancelled;
        reservation.CancelledAtUtc = nowUtc;
        reservation.CancellationReason =
            "Yönetici tarafından ders listesinden çıkarıldı.";

        CategoryCreditService.Refund(reservation, "admin:reservation-cancellation", "Yönetici grup rezervasyonunu iptal etti.");

        reservation.MemberProfile.UpdatedAtUtc = nowUtc;

        await dbContext.SaveChangesAsync();
        return ReservationResult.Ok();
    }

    private async Task<ReservationResult> RunAsync(Func<Task<ReservationResult>> operation)
    {
        try
        {
            await using var transaction = dbContext.Database.IsRelational()
                ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable) : null;
            var result = await operation();
            if (result.Succeeded && transaction is not null) await transaction.CommitAsync();
            return result;
        }
        catch (Exception exception) when (exception is DbUpdateException ||
            exception.GetBaseException() is Npgsql.PostgresException { SqlState: "40001" or "40P01" })
        { return ReservationResult.Fail("Ders veya hak bakiyesi başka bir işlemle değişti. Sayfayı yenileyip tekrar deneyin."); }
    }
}

public record ReservationResult(bool Succeeded, string? ErrorMessage)
{
    public static ReservationResult Ok()
    {
        return new ReservationResult(true, null);
    }

    public static ReservationResult Fail(string message)
    {
        return new ReservationResult(false, message);
    }
}
