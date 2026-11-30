using Microsoft.EntityFrameworkCore;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Services;
using NO23.Web.ViewModels.TrainerPanel;

namespace NO23.Tests;

public partial class PersonalTrainingCalendarServiceTests
{
    [Fact]
    public async Task WeeklyProgram_UsesItsOwnTimeForEachDay()
    {
        await using var db = CreateDbContext();
        var (trainer, member) = await SeedAsync(db);
        var week = ClubTime.Monday(ClubTime.Now.AddDays(14));
        UsePackage(member, week, 12, "12-pt");
        await db.SaveChangesAsync();
        var input = new WeeklyPersonalSessionInput
        {
            MemberProfileId = member.Id, Week = week, Time = new TimeOnly(11, 0), DurationMinutes = 50,
            Days = [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday],
            DayTimes = new() { [DayOfWeek.Monday] = new TimeOnly(19, 0), [DayOfWeek.Wednesday] = new TimeOnly(20, 0) }
        };

        var result = await new PersonalTrainingCalendarService(db).CreateWeeklyByAdminAsync(trainer.Id, input);

        Assert.True(result.Succeeded, result.Message);
        var starts = (await db.PersonalTrainingSessions.Select(item => item.StartsAtUtc).ToListAsync()).Select(ClubTime.ToLocal).ToList();
        Assert.Equal(12, starts.Count);
        Assert.All(starts.Where(start => start.DayOfWeek == DayOfWeek.Monday), start => Assert.Equal(19, start.Hour));
        Assert.All(starts.Where(start => start.DayOfWeek == DayOfWeek.Wednesday), start => Assert.Equal(20, start.Hour));
        // A day without its own time uses the default time.
        Assert.All(starts.Where(start => start.DayOfWeek == DayOfWeek.Friday), start => Assert.Equal(11, start.Hour));
    }

    [Fact]
    public async Task DuetMembers_CanShareTheTrainersSlot_TwoAtMost()
    {
        await using var db = CreateDbContext();
        var (trainer, efe) = await SeedAsync(db);
        var week = ClubTime.Monday(ClubTime.Now.AddDays(14));
        UsePackage(efe, week, 8, DuetLessons.PackageSlug);
        var emre = AddMember(db, trainer, "emre", week, 8, DuetLessons.PackageSlug);
        var third = AddMember(db, trainer, "third", week, 8, DuetLessons.PackageSlug);
        await db.SaveChangesAsync();
        var service = new PersonalTrainingCalendarService(db);

        Assert.True((await service.CreateWeeklyByAdminAsync(trainer.Id, TuesdayThursdayAtSeven(efe.Id, week))).Succeeded);
        var emreResult = await service.CreateWeeklyByAdminAsync(trainer.Id, TuesdayThursdayAtSeven(emre.Id, week));
        Assert.True(emreResult.Succeeded, emreResult.Message);
        Assert.Equal(await db.PersonalTrainingSessions.CountAsync(item => item.MemberProfileId == efe.Id),
            await db.PersonalTrainingSessions.CountAsync(item => item.MemberProfileId == emre.Id));

        var thirdResult = await service.CreateWeeklyByAdminAsync(trainer.Id, TuesdayThursdayAtSeven(third.Id, week));
        Assert.False(thirdResult.Succeeded);
        Assert.Contains("en fazla 2", thirdResult.Message);
        Assert.Equal(0, await db.PersonalTrainingSessions.CountAsync(item => item.MemberProfileId == third.Id));
    }

    [Fact]
    public async Task SharedSlot_IsRefused_WhenAMemberIsNotOnTheDuetPackage()
    {
        await using var db = CreateDbContext();
        var (trainer, regular) = await SeedAsync(db);
        var week = ClubTime.Monday(ClubTime.Now.AddDays(14));
        UsePackage(regular, week, 8, "8-pt");
        var duet = AddMember(db, trainer, "duet", week, 8, DuetLessons.PackageSlug);
        await db.SaveChangesAsync();
        var service = new PersonalTrainingCalendarService(db);
        Assert.True((await service.CreateWeeklyByAdminAsync(trainer.Id, TuesdayThursdayAtSeven(regular.Id, week))).Succeeded);

        var weekly = await service.CreateWeeklyByAdminAsync(trainer.Id, TuesdayThursdayAtSeven(duet.Id, week));
        var tuesday = ClubTime.ToUtc(week.AddDays(1).AddHours(7));
        var single = await service.CreateByAdminAsync(trainer.Id, duet.Id, tuesday, 50, null);

        Assert.False(weekly.Succeeded);
        Assert.Contains("DÜET", weekly.Message);
        Assert.False(single.Succeeded);
        Assert.Contains("DÜET", single.Message);
        Assert.Equal(0, await db.PersonalTrainingSessions.CountAsync(item => item.MemberProfileId == duet.Id));
    }

    [Fact]
    public async Task DuetLesson_SingleAddAndMove_FollowTheSameRule()
    {
        await using var db = CreateDbContext();
        var (trainer, efe) = await SeedAsync(db);
        var week = ClubTime.Monday(ClubTime.Now.AddDays(14));
        UsePackage(efe, week, 8, DuetLessons.PackageSlug);
        var emre = AddMember(db, trainer, "emre", week, 8, DuetLessons.PackageSlug);
        await db.SaveChangesAsync();
        var service = new PersonalTrainingCalendarService(db);
        var tuesday = ClubTime.ToUtc(week.AddDays(1).AddHours(7));

        Assert.True((await service.CreateByAdminAsync(trainer.Id, efe.Id, tuesday, 50, null)).Succeeded);
        Assert.True((await service.CreateByAdminAsync(trainer.Id, emre.Id, tuesday, 50, null)).Succeeded);
        // The same member can never have two lessons at once.
        Assert.False((await service.CreateByAdminAsync(trainer.Id, emre.Id, tuesday, 50, null)).Succeeded);
        // A duet shares one slot exactly: a different length does not fit.
        var wednesday = tuesday.AddDays(1);
        Assert.True((await service.CreateByAdminAsync(trainer.Id, efe.Id, wednesday, 50, null)).Succeeded);
        Assert.False((await service.CreateByAdminAsync(trainer.Id, emre.Id, wednesday, 60, null)).Succeeded);
    }

    [Fact]
    public void CanShareTrainer_NeedsSameSlotAndDuetOnBothSides()
    {
        var start = new DateTime(2026, 12, 1, 4, 0, 0, DateTimeKind.Utc);
        var lesson = new DuetLessons.Lesson(1, start, 50, true);

        Assert.True(DuetLessons.CanShareTrainer(lesson, []));
        Assert.True(DuetLessons.CanShareTrainer(lesson, [new(2, start, 50, true)]));
        Assert.False(DuetLessons.CanShareTrainer(lesson, [new(2, start, 50, false)]));
        Assert.False(DuetLessons.CanShareTrainer(lesson with { IsDuet = false }, [new(2, start, 50, true)]));
        Assert.False(DuetLessons.CanShareTrainer(lesson, [new(2, start.AddMinutes(10), 50, true)]));
        Assert.False(DuetLessons.CanShareTrainer(lesson, [new(2, start, 60, true)]));
        Assert.False(DuetLessons.CanShareTrainer(lesson, [new(2, start, 50, true), new(3, start, 50, true)]));
    }

    private static WeeklyPersonalSessionInput TuesdayThursdayAtSeven(int memberId, DateTime week) => new()
    {
        MemberProfileId = memberId, Week = week, Time = new TimeOnly(7, 0), DurationMinutes = 50,
        Days = [DayOfWeek.Tuesday, DayOfWeek.Thursday]
    };

    private static void UsePackage(MemberProfile member, DateTime week, int lessons, string slug)
    {
        member.MembershipStartsAtUtc = ClubTime.ToUtc(week);
        member.MembershipEndsAtUtc = ClubTime.ToUtc(week.AddDays(28));
        member.RemainingClassCredits = lessons;
        member.MembershipPackageOption = null;
        member.ServicePackageVariant = new ServicePackageVariant
        {
            Name = $"{lessons} Ders", PersonalTrainingSessionCount = lessons,
            ServicePackage = new ServicePackage { Name = slug, Slug = slug, Category = ServicePackageCategory.PersonalTraining }
        };
    }

    private static MemberProfile AddMember(NO23.Web.Data.ApplicationDbContext db, Trainer trainer, string name, DateTime week, int lessons, string slug)
    {
        var member = new MemberProfile
        {
            ApplicationUser = new ApplicationUser { UserName = $"{name}@test.local", Email = $"{name}@test.local" },
            MembershipPackage = new MembershipPackage
            {
                Code = MembershipPackageCode.Pro, Name = "Pro", Audience = "Test", Description = "Test", WeeklyClassLimit = 4
            },
            AssignedTrainer = trainer
        };
        UsePackage(member, week, lessons, slug);
        db.Add(member);
        return member;
    }
}
