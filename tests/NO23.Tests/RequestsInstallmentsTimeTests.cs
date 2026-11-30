using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Extensions;
using NO23.Web.Services;

namespace NO23.Tests;

// One-to-one requests become calendar lessons; overdue installments; club time (Istanbul).
public class RequestsInstallmentsTimeTests
{
    [Fact]
    public async Task ScheduledRequest_FollowsItsLessonInTheCalendar()
    {
        await using var db = Db();
        var (member, trainer, request) = await SeedAsync(db, credits: 4);
        var requests = Requests(db);
        var start = ClubTime.Today.AddDays(3).AddHours(10);
        Assert.True((await requests.UpdateByTrainerAsync(trainer.ApplicationUserId!, request.Id,
            PersonalTrainingRequestStatus.Scheduled, start, null)).Succeeded);
        var lesson = await db.PersonalTrainingSessions.SingleAsync();
        var calendar = new PersonalTrainingCalendarService(db);

        var newStart = ClubTime.ToUtc(start.AddDays(1).AddHours(2));
        Assert.True((await calendar.ChangeStatusAsync(trainer.Id, lesson.Id, PersonalTrainingSessionStatus.Postponed,
            newStart, "admin", null)).Succeeded);
        Assert.Equal(PersonalTrainingRequestStatus.Scheduled, request.Status);
        Assert.Equal(newStart, request.ScheduledAtUtc);

        Assert.True((await calendar.ChangeStatusAsync(trainer.Id, lesson.Id, PersonalTrainingSessionStatus.Cancelled,
            null, "admin", null)).Succeeded);
        Assert.Equal(PersonalTrainingRequestStatus.Cancelled, request.Status);
        Assert.NotNull(request.CancelledAtUtc);
    }

    [Fact]
    public async Task SchedulingARequest_IsRefusedWhenTheTrainerIsBusy()
    {
        await using var db = Db();
        var (member, trainer, request) = await SeedAsync(db, credits: 4);
        var other = Member("efe", "Efe", "Toru");
        Give(other, 4);
        db.Add(other);
        await db.SaveChangesAsync();
        var start = ClubTime.Today.AddDays(3).AddHours(10);
        Assert.True((await new PersonalTrainingCalendarService(db).CreateByAdminAsync(trainer.Id, other.Id,
            ClubTime.ToUtc(start), 50, null)).Succeeded);

        var result = await Requests(db).UpdateByTrainerAsync(trainer.ApplicationUserId!, request.Id,
            PersonalTrainingRequestStatus.Scheduled, start.AddMinutes(20), null);

        Assert.False(result.Succeeded);
        Assert.Contains("Efe Toru ile birebir dersi var", result.ErrorMessage);
        Assert.Equal(PersonalTrainingRequestStatus.Pending, request.Status);
        Assert.Null(request.PersonalTrainingSessionId);
        Assert.Single(db.PersonalTrainingSessions);
    }

    [Fact]
    public async Task SchedulingARequest_NeedsAOneToOneCredit()
    {
        await using var db = Db();
        var (_, trainer, request) = await SeedAsync(db, credits: 0);

        var result = await Requests(db).UpdateByTrainerAsync(trainer.ApplicationUserId!, request.Id,
            PersonalTrainingRequestStatus.Scheduled, ClubTime.Today.AddDays(3).AddHours(10), null);

        Assert.False(result.Succeeded);
        Assert.Equal(PersonalTrainingRequestStatus.Pending, request.Status);
        Assert.Empty(db.PersonalTrainingSessions);
    }

    [Fact]
    public async Task AdminRescheduling_MovesTheLesson_AndMemberCancellingRemovesIt()
    {
        await using var db = Db();
        var (member, _, request) = await SeedAsync(db, credits: 4);
        var requests = Requests(db);
        var start = ClubTime.Today.AddDays(3).AddHours(10);
        Assert.True((await requests.UpdateByAdminAsync(request.Id, PersonalTrainingRequestStatus.Scheduled, start, null)).Succeeded);
        var lesson = await db.PersonalTrainingSessions.SingleAsync();

        Assert.True((await requests.UpdateByAdminAsync(request.Id, PersonalTrainingRequestStatus.Scheduled,
            start.AddHours(4), "Saat değişti")).Succeeded);
        Assert.Equal(ClubTime.ToUtc(start.AddHours(4)), lesson.StartsAtUtc);
        Assert.Single(db.PersonalTrainingSessions);
        Assert.Equal("Saat değişti", request.AdminNote);

        Assert.True((await requests.CancelByMemberAsync(member.ApplicationUserId, request.Id)).Succeeded);
        Assert.Equal(PersonalTrainingSessionStatus.Cancelled, lesson.Status);
        Assert.Equal(PersonalTrainingRequestStatus.Cancelled, request.Status);
        Assert.Equal(4, member.LessonAccounts.Single(a => a.PeriodId == member.LessonPeriodId &&
            a.Category == LessonCategory.PersonalTraining).Remaining);
    }

    [Fact]
    public async Task OverdueInstallments_AreUnpaidPastDueOnValidPlans()
    {
        await using var db = Db();
        var member = Member("selin", "Selin", "Kaya");
        member.ApplicationUser.PhoneNumber = "0555 000 1234";
        var today = new DateOnly(2026, 12, 10);
        Order Plan(string number, OrderStatus status = OrderStatus.Confirmed, PaymentStatus payment = PaymentStatus.Pending, bool manual = true) =>
            new() { OrderNumber = number, MemberProfile = member, IsManualPayment = manual, Status = status, PaymentStatus = payment };
        var open = Plan("NO23-1");
        open.PaymentInstallments.Add(new() { Number = 1, Amount = 1000, DueDate = today.AddDays(-40), PaidOn = today.AddDays(-39) });
        open.PaymentInstallments.Add(new() { Number = 2, Amount = 1000, DueDate = today.AddDays(-10) });
        open.PaymentInstallments.Add(new() { Number = 3, Amount = 1000, DueDate = today });
        var cancelled = Plan("NO23-2", status: OrderStatus.Cancelled);
        cancelled.PaymentInstallments.Add(new() { Number = 1, Amount = 500, DueDate = today.AddDays(-5) });
        var refunded = Plan("NO23-3", payment: PaymentStatus.Refunded);
        refunded.PaymentInstallments.Add(new() { Number = 1, Amount = 500, DueDate = today.AddDays(-5) });
        db.Orders.AddRange(open, cancelled, refunded);
        await db.SaveChangesAsync();

        var rows = await OverdueInstallments.ListAsync(db, today);
        var summary = await OverdueInstallments.SummaryAsync(db, today);

        var row = Assert.Single(rows);
        Assert.Equal(("Selin Kaya", "0555 000 1234", 2, 3, 10), (row.CustomerName, row.Phone, row.Number, row.InstallmentCount, row.DaysLate));
        Assert.Equal((1, 1000m), summary);
    }

    [Fact]
    public void ClubTime_IsIstanbulWhateverTheServerZone()
    {
        var utc = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

        Assert.Equal(new DateTime(2026, 12, 1, 12, 0, 0), utc.ToClubTime());
        Assert.Equal(utc, ClubTime.ToUtc(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Local)));
    }

    private static async Task<(MemberProfile Member, Trainer Trainer, PersonalTrainingRequest Request)> SeedAsync(ApplicationDbContext db, int credits)
    {
        var member = Member("selin", "Selin", "Kaya");
        member.MembershipPackage.IncludesPersonalTrainingSupport = true;
        if (credits > 0) Give(member, credits);
        var trainer = new Trainer
        {
            FirstName = "Deniz", LastName = "Arslan", Specialty = "PT", IsActive = true,
            ApplicationUser = new ApplicationUser { UserName = "coach@test.local", Email = "coach@test.local" }
        };
        var request = new PersonalTrainingRequest
        {
            MemberProfile = member, Trainer = trainer, PreferredDate = DateOnly.FromDateTime(ClubTime.Today.AddDays(3)),
            PreferredTimeWindow = PersonalTrainingRequestService.PreferredTimeWindows[0]
        };
        db.PersonalTrainingRequests.Add(request);
        await db.SaveChangesAsync();
        return (member, trainer, request);
    }

    private static void Give(MemberProfile member, int lessons)
    {
        member.MembershipStartsAtUtc = DateTime.UtcNow.AddDays(-1);
        member.MembershipEndsAtUtc = DateTime.UtcNow.AddMonths(3);
        CategoryCreditService.Initialize(member, new ServicePackageVariant { PersonalTrainingSessionCount = lessons }, "test-purchase");
    }

    private static MemberProfile Member(string login, string firstName, string lastName) => new()
    {
        ApplicationUser = new ApplicationUser { UserName = $"{login}@test.local", Email = $"{login}@test.local", FirstName = firstName, LastName = lastName },
        MembershipPackage = new MembershipPackage { Code = MembershipPackageCode.Pro, Name = "Pro", Audience = "Test", Description = "Test" }
    };

    private static PersonalTrainingRequestService Requests(ApplicationDbContext db) => new(db, new ClubClock(TimeProvider.System));

    private static ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
