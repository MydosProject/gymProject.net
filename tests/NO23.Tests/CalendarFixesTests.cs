using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Hubs;
using NO23.Web.Services;
using NO23.Web.ViewModels;

namespace NO23.Tests;

// Findings from testing the admin and trainer calendars end to end.
public class CalendarFixesTests
{
    [Fact]
    public async Task FinishedLesson_CorrectedToCancelled_GivesTheCreditBack()
    {
        await using var db = Db();
        var member = Member(db, new() { PersonalTrainingSessionCount = 2 });
        await db.SaveChangesAsync();
        var service = new PersonalTrainingCalendarService(db);
        var lesson = await PastLessonAsync(db, service, member);
        Assert.True((await service.ChangeStatusAsync(lesson.TrainerId, lesson.Id, PersonalTrainingSessionStatus.Completed, null, "auto", null)).Succeeded);
        Assert.Equal(1, Pt(member).Remaining);

        var result = await service.ChangeStatusAsync(lesson.TrainerId, lesson.Id, PersonalTrainingSessionStatus.Cancelled, null, "admin", "Ders yapılmadı");

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains("iade", result.Message);
        Assert.Equal(PersonalTrainingSessionStatus.Cancelled, lesson.Status);
        Assert.False(lesson.CreditConsumed);
        Assert.Equal(2, Pt(member).Remaining);
        var history = lesson.History.OrderBy(item => item.ChangedAtUtc).Last();
        Assert.Equal(PersonalTrainingSessionStatus.Completed, history.PreviousStatus);
        Assert.Equal("Ders yapılmadı", history.Note);
        // A cancelled lesson is final: it cannot be turned back into a used credit.
        Assert.False((await service.ChangeStatusAsync(lesson.TrainerId, lesson.Id, PersonalTrainingSessionStatus.Completed, null, "admin", null)).Succeeded);
        Assert.Equal(2, Pt(member).Remaining);
    }

    [Fact]
    public async Task FinishedLesson_SwitchingCompletedAndNoShow_KeepsTheCreditUsed()
    {
        await using var db = Db();
        var member = Member(db, new() { PersonalTrainingSessionCount = 2 });
        await db.SaveChangesAsync();
        var service = new PersonalTrainingCalendarService(db);
        var lesson = await PastLessonAsync(db, service, member);
        Assert.True((await service.ChangeStatusAsync(lesson.TrainerId, lesson.Id, PersonalTrainingSessionStatus.Completed, null, "auto", null)).Succeeded);

        Assert.True((await service.ChangeStatusAsync(lesson.TrainerId, lesson.Id, PersonalTrainingSessionStatus.NoShow, null, "admin", null)).Succeeded);
        Assert.Equal(PersonalTrainingSessionStatus.NoShow, lesson.Status);
        Assert.True((await service.ChangeStatusAsync(lesson.TrainerId, lesson.Id, PersonalTrainingSessionStatus.Completed, null, "admin", null)).Succeeded);

        Assert.True(lesson.CreditConsumed);
        Assert.Equal(1, Pt(member).Remaining);
        Assert.False((await service.ChangeStatusAsync(lesson.TrainerId, lesson.Id, PersonalTrainingSessionStatus.Postponed,
            DateTime.UtcNow.AddDays(2), "admin", null)).Succeeded);
    }

    [Fact]
    public async Task Conflict_NamesTheMembersOtherLessonAndTime()
    {
        await using var db = Db();
        var member = Member(db, new() { PersonalTrainingSessionCount = 4 });
        var other = new Trainer { FirstName = "Ece", LastName = "Kaya", IsActive = true };
        db.Add(other);
        await db.SaveChangesAsync();
        var service = new PersonalTrainingCalendarService(db);
        var start = ClubTime.ToUtc(ClubTime.Today.AddDays(2).AddHours(10));
        Assert.True((await service.CreateByAdminAsync(other.Id, member.Id, start, 50, null)).Succeeded);

        var result = await service.CreateByAdminAsync(member.AssignedTrainerId!.Value, member.Id, start.AddMinutes(30), 50, null);

        Assert.False(result.Succeeded);
        Assert.Equal(CalendarConflictText.MemberLesson(start, 50, "Ece Kaya"), result.Message);
    }

    [Fact]
    public async Task Conflict_NamesTheTrainersGroupClass()
    {
        await using var db = Db();
        var member = Member(db, new() { PersonalTrainingSessionCount = 4 });
        var start = ClubTime.ToUtc(ClubTime.Today.AddDays(2).AddHours(18));
        db.Add(new ClassSession { StartsAtUtc = start, GroupClass = new() { Trainer = member.AssignedTrainer!, Name = "Bootcamp",
            CreditCategory = LessonCategory.Performance, Capacity = 8, DurationMinutes = 50, IsActive = true } });
        await db.SaveChangesAsync();

        var result = await new PersonalTrainingCalendarService(db)
            .CreateByAdminAsync(member.AssignedTrainerId!.Value, member.Id, start.AddMinutes(20), 50, null);

        Assert.False(result.Succeeded);
        Assert.Contains("\"Bootcamp\" grup dersi", result.Message);
        Assert.Contains(CalendarConflictText.Span(start, 50), result.Message);
    }

    [Fact]
    public async Task AddingAMemberFromTheAdminCalendar_SpeaksAboutTheMember()
    {
        await using var db = Db();
        var member = Member(db, new() { PerformanceClassCreditCount = 8 });
        var reformer = new ClassSession { StartsAtUtc = DateTime.UtcNow.AddDays(2), GroupClass = new() { Trainer = member.AssignedTrainer!,
            Name = "Reformer", CreditCategory = LessonCategory.Reformer, Capacity = 8, DurationMinutes = 50, IsActive = true } };
        db.Add(reformer);
        await db.SaveChangesAsync();
        var service = new ClassReservationService(db);

        var byAdmin = await service.ReserveAsync(member.ApplicationUserId, reformer.Id, byStaff: true);
        var byMember = await service.ReserveAsync(member.ApplicationUserId, reformer.Id);

        Assert.Equal("Üyenin Reformer ders hakkı bulunmuyor. Başka kategorinin hakkı kullanılamaz.", byAdmin.ErrorMessage);
        Assert.Equal("Reformer ders hakkın bulunmuyor. Başka kategorinin hakkı kullanılamaz.", byMember.ErrorMessage);
    }

    [Fact]
    public async Task MoveNotification_TellsTheNewTimeRangeAndLength()
    {
        await using var db = Db();
        var member = Member(db, new() { PersonalTrainingSessionCount = 4 });
        member.AssignedTrainer!.LastName = "Arslan";
        var start = ClubTime.ToUtc(ClubTime.Today.AddDays(3).AddHours(10));
        var lesson = new PersonalTrainingSession { Trainer = member.AssignedTrainer, MemberProfile = member, StartsAtUtc = start, DurationMinutes = 75 };
        db.Add(lesson);
        await db.SaveChangesAsync();
        var notifications = new UserNotificationRealtimeService(new UserNotificationService(db), new SilentHub());

        await CalendarMoveNotifier.PublishAsync(db, notifications,
            new CalendarMoveInput { Kind = CalendarMoveInput.Personal, Id = lesson.Id, Start = ClubTime.ToLocal(start), DurationMinutes = 75 },
            notifyTrainer: false);

        var message = Assert.Single(db.UserNotifications).Message;
        Assert.Equal($"QA Arslan ile birebir dersin {ClubTime.ToLocal(start):dd.MM.yyyy} 10:00–11:15 (75 dk) olarak güncellendi.", message);
    }

    private static async Task<PersonalTrainingSession> PastLessonAsync(ApplicationDbContext db, PersonalTrainingCalendarService service, MemberProfile member)
    {
        Assert.True((await service.CreateByAdminAsync(member.AssignedTrainerId!.Value, member.Id, DateTime.UtcNow.AddDays(1), 50, null)).Succeeded);
        var lesson = await db.PersonalTrainingSessions.Include(item => item.History).SingleAsync();
        lesson.StartsAtUtc = DateTime.UtcNow.AddHours(-2); // The lesson time has passed.
        await db.SaveChangesAsync();
        return lesson;
    }

    private static MemberLessonAccount Pt(MemberProfile member) =>
        member.LessonAccounts.Single(account => account.PeriodId == member.LessonPeriodId && account.Category == LessonCategory.PersonalTraining);

    private static MemberProfile Member(ApplicationDbContext db, ServicePackageVariant definition)
    {
        var member = new MemberProfile
        {
            ApplicationUser = new() { UserName = Guid.NewGuid().ToString(), FirstName = "Selin", LastName = "Kaya" },
            MembershipPackage = new() { Code = MembershipPackageCode.Start },
            AssignedTrainer = new() { FirstName = "QA", IsActive = true },
            MembershipStartsAtUtc = DateTime.UtcNow.AddDays(-1),
            MembershipEndsAtUtc = DateTime.UtcNow.AddMonths(6)
        };
        CategoryCreditService.Initialize(member, definition, "test-purchase");
        db.Add(member);
        return member;
    }

    private static ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private sealed class SilentHub : IHubContext<UserNotificationHub>, IHubClients, IClientProxy, IGroupManager
    {
        IHubClients IHubContext<UserNotificationHub>.Clients => this;
        IGroupManager IHubContext<UserNotificationHub>.Groups => this;
        public IClientProxy All => this;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => this;
        public IClientProxy Client(string connectionId) => this;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => this;
        public IClientProxy Group(string groupName) => this;
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => this;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => this;
        public IClientProxy User(string userId) => this;
        public IClientProxy Users(IReadOnlyList<string> userIds) => this;
        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
