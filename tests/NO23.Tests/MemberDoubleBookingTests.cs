using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Services;
using NO23.Web.ViewModels.TrainerPanel;

namespace NO23.Tests;

// A member is in one place at a time: one-to-one lessons and group class bookings may not overlap.
public class MemberDoubleBookingTests
{
    [Fact]
    public async Task OneToOneLesson_IsRefused_OverTheMembersGroupBooking()
    {
        await using var db = Db();
        var (member, reformer) = await MemberWithReformerBookingAsync(db);
        var service = new PersonalTrainingCalendarService(db);

        var result = await service.CreateByAdminAsync(member.AssignedTrainerId!.Value, member.Id, reformer.StartsAtUtc.AddMinutes(20), 50, null);

        Assert.False(result.Succeeded);
        Assert.Equal(CalendarConflictText.MemberGroupBooking(reformer.StartsAtUtc, 50, "Reformer"), result.Message);
        Assert.Equal(0, await db.PersonalTrainingSessions.CountAsync());
    }

    [Fact]
    public async Task OneToOneLesson_RightAfterTheGroupClass_IsAllowed()
    {
        await using var db = Db();
        var (member, reformer) = await MemberWithReformerBookingAsync(db);

        var result = await new PersonalTrainingCalendarService(db)
            .CreateByAdminAsync(member.AssignedTrainerId!.Value, member.Id, reformer.StartsAtUtc.AddMinutes(50), 50, null);

        Assert.True(result.Succeeded, result.Message);
    }

    [Fact]
    public async Task CancelledBooking_DoesNotBlockTheSlot()
    {
        await using var db = Db();
        var (member, reformer) = await MemberWithReformerBookingAsync(db);
        (await db.ClassReservations.SingleAsync()).Status = ClassReservationStatus.Cancelled;
        await db.SaveChangesAsync();

        var result = await new PersonalTrainingCalendarService(db)
            .CreateByAdminAsync(member.AssignedTrainerId!.Value, member.Id, reformer.StartsAtUtc, 50, null);

        Assert.True(result.Succeeded, result.Message);
    }

    [Fact]
    public async Task MovingALessonOntoTheGroupBooking_IsRefused()
    {
        await using var db = Db();
        var (member, reformer) = await MemberWithReformerBookingAsync(db);
        var service = new PersonalTrainingCalendarService(db);
        Assert.True((await service.CreateByAdminAsync(member.AssignedTrainerId!.Value, member.Id, reformer.StartsAtUtc.AddHours(3), 50, null)).Succeeded);
        var lesson = await db.PersonalTrainingSessions.SingleAsync();

        var result = await service.ChangeStatusAsync(lesson.TrainerId, lesson.Id, PersonalTrainingSessionStatus.Postponed,
            reformer.StartsAtUtc.AddMinutes(-30), "admin", null);

        Assert.False(result.Succeeded);
        Assert.Contains("\"Reformer\" grup dersi rezervasyonu var", result.Message);
        Assert.Equal(reformer.StartsAtUtc.AddHours(3), (await db.PersonalTrainingSessions.AsNoTracking().SingleAsync()).StartsAtUtc);
    }

    [Fact]
    public async Task WeeklyProgram_StopsAtTheGroupBookingAndAddsNothing()
    {
        await using var db = Db();
        var (member, reformer) = await MemberWithReformerBookingAsync(db);
        var local = ClubTime.ToLocal(reformer.StartsAtUtc);
        var input = new WeeklyPersonalSessionInput
        {
            MemberProfileId = member.Id, Week = ClubTime.Monday(local), Days = [local.DayOfWeek],
            Time = TimeOnly.FromDateTime(local), DurationMinutes = 50, Weeks = 2
        };

        var result = await new PersonalTrainingCalendarService(db).CreateWeeklyByAdminAsync(member.AssignedTrainerId!.Value, input);

        Assert.False(result.Succeeded);
        Assert.Contains("\"Reformer\" grup dersi rezervasyonu var", result.Message);
        Assert.Contains("Hiçbir ders eklenmedi", result.Message);
        Assert.Equal(0, await db.PersonalTrainingSessions.CountAsync());
    }

    [Fact]
    public async Task GroupBooking_IsRefused_OverTheMembersOneToOneLesson()
    {
        await using var db = Db();
        var member = Member(db);
        var start = ClubTime.ToUtc(ClubTime.Today.AddDays(3).AddHours(18));
        db.Add(new PersonalTrainingSession { Trainer = member.AssignedTrainer!, MemberProfile = member, StartsAtUtc = start.AddMinutes(-20), DurationMinutes = 50 });
        var reformer = Session(start);
        db.Add(reformer);
        await db.SaveChangesAsync();
        var service = new ClassReservationService(db);

        var byAdmin = await service.ReserveAsync(member.ApplicationUserId, reformer.Id, byStaff: true);
        var byMember = await service.ReserveAsync(member.ApplicationUserId, reformer.Id);

        Assert.Equal(CalendarConflictText.MemberLesson(start.AddMinutes(-20), 50, "QA Eğitmen"), byAdmin.ErrorMessage);
        Assert.Equal($"{CalendarConflictText.Span(start.AddMinutes(-20), 50)} arasında QA Eğitmen ile birebir dersin var.", byMember.ErrorMessage);
        Assert.Equal(0, await db.ClassReservations.CountAsync());
    }

    [Fact]
    public async Task GroupBooking_IsRefused_OverAnotherGroupBooking_ButTheSameClassCanBeBookedAgain()
    {
        await using var db = Db();
        var (member, reformer) = await MemberWithReformerBookingAsync(db);
        var overlapping = Session(reformer.StartsAtUtc.AddMinutes(30), "Mat Pilates");
        db.Add(overlapping);
        await db.SaveChangesAsync();
        var service = new ClassReservationService(db);

        var second = await service.ReserveAsync(member.ApplicationUserId, overlapping.Id);
        Assert.Equal($"{CalendarConflictText.Span(reformer.StartsAtUtc, 50)} arasında \"Reformer\" dersine rezervasyonun var.", second.ErrorMessage);

        // Re-booking a class the member had cancelled is not a clash with itself.
        var booking = await db.ClassReservations.SingleAsync();
        Assert.True((await service.CancelAsync(member.ApplicationUserId, booking.Id)).Succeeded);
        var again = await service.ReserveAsync(member.ApplicationUserId, reformer.Id);
        Assert.True(again.Succeeded, again.ErrorMessage);
    }

    private static async Task<(MemberProfile Member, ClassSession Reformer)> MemberWithReformerBookingAsync(ApplicationDbContext db)
    {
        var member = Member(db);
        var reformer = Session(ClubTime.ToUtc(ClubTime.Today.AddDays(3).AddHours(18)));
        db.Add(reformer);
        await db.SaveChangesAsync();
        var booked = await new ClassReservationService(db).ReserveAsync(member.ApplicationUserId, reformer.Id, byStaff: true);
        Assert.True(booked.Succeeded, booked.ErrorMessage);
        return (member, reformer);
    }

    // A Reformer class taught by another trainer, so only the member's own calendar can clash.
    private static ClassSession Session(DateTime startUtc, string name = "Reformer") => new()
    {
        StartsAtUtc = startUtc, Status = ClassSessionStatus.Scheduled,
        GroupClass = new()
        {
            Trainer = new() { FirstName = "Grup", LastName = "Eğitmeni", IsActive = true }, Name = name,
            CreditCategory = LessonCategory.Reformer, Capacity = 8, DurationMinutes = 50, IsActive = true
        }
    };

    private static MemberProfile Member(ApplicationDbContext db)
    {
        var member = new MemberProfile
        {
            ApplicationUser = new() { UserName = Guid.NewGuid().ToString(), FirstName = "Selin", LastName = "Kaya" },
            MembershipPackage = new() { Code = MembershipPackageCode.Start },
            AssignedTrainer = new() { FirstName = "QA", LastName = "Eğitmen", IsActive = true },
            MembershipStartsAtUtc = DateTime.UtcNow.AddDays(-1),
            MembershipEndsAtUtc = DateTime.UtcNow.AddMonths(6)
        };
        CategoryCreditService.Initialize(member, new ServicePackageVariant { PersonalTrainingSessionCount = 8, ReformerClassCreditCount = 8 }, "test-purchase");
        db.Add(member);
        return member;
    }

    private static ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
