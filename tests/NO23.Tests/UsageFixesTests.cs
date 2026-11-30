using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Services;
using NO23.Web.Services.Payments;
using NO23.Web.ViewModels.Admin;
using NO23.Web.ViewModels.TrainerPanel;

namespace NO23.Tests;

// Fixes found while using the app end to end (trainer, member, admin).
public class UsageFixesTests
{
    [Fact]
    public async Task TrainerDashboard_CountsAndListsCalendarLessons()
    {
        await using var db = Db();
        var user = new ApplicationUser { UserName = "coach@test.local", Email = "coach@test.local" };
        var trainer = new Trainer { FirstName = "Deniz", LastName = "Arslan", Specialty = "PT", ApplicationUser = user };
        var member = Member("efe", "Efe", "Toru");
        var soon = DateTime.UtcNow.AddDays(1);
        db.PersonalTrainingSessions.AddRange(
            new PersonalTrainingSession { Trainer = trainer, MemberProfile = member, StartsAtUtc = soon, DurationMinutes = 50 },
            new PersonalTrainingSession { Trainer = trainer, MemberProfile = member, StartsAtUtc = soon.AddDays(2), DurationMinutes = 50,
                Status = PersonalTrainingSessionStatus.Postponed },
            new PersonalTrainingSession { Trainer = trainer, MemberProfile = member, StartsAtUtc = soon.AddDays(3), DurationMinutes = 50,
                Status = PersonalTrainingSessionStatus.Cancelled },
            new PersonalTrainingSession { Trainer = trainer, MemberProfile = member, StartsAtUtc = DateTime.UtcNow.AddDays(-2), DurationMinutes = 50 });
        await db.SaveChangesAsync();
        var controller = new NO23.Web.Areas.Trainer.Controllers.DashboardController(db)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Id)], "test"))
                }
            }
        };

        var model = Assert.IsType<TrainerDashboardViewModel>(Assert.IsType<ViewResult>(await controller.Index()).Model);

        Assert.Equal(2, model.UpcomingPersonalTrainingCount);
        Assert.Equal(["Birebir · Efe Toru", "Birebir · Efe Toru"],
            model.UpcomingClassSessions.Where(item => item.IsPersonal).Select(item => item.ClassName));
    }

    [Fact]
    public async Task PlanningALesson_AssignsTheTrainerOnlyWhenTheMemberHasNone()
    {
        await using var db = Db();
        var coach = new Trainer { FirstName = "Deniz", LastName = "Arslan", Specialty = "PT" };
        var other = new Trainer { FirstName = "Ece", LastName = "Kaya", Specialty = "Pilates" };
        var unassigned = Member("efe", "Efe", "Toru");
        var assigned = Member("selin", "Selin", "Kaya");
        assigned.AssignedTrainer = other;
        foreach (var member in new[] { unassigned, assigned })
        {
            member.MembershipStartsAtUtc = DateTime.UtcNow.AddDays(-1);
            member.MembershipEndsAtUtc = DateTime.UtcNow.AddDays(60);
            member.RemainingClassCredits = 8;
            member.ServicePackageVariant = new ServicePackageVariant { Name = "8 Ders", PersonalTrainingSessionCount = 8,
                ServicePackage = new ServicePackage { Name = "PT", Slug = "pt-8" } };
        }
        db.Trainers.AddRange(coach, other);
        db.MemberProfiles.AddRange(unassigned, assigned);
        await db.SaveChangesAsync();
        var service = new PersonalTrainingCalendarService(db);
        var start = ClubTime.ToUtc(ClubTime.Today.AddDays(3).AddHours(10));

        Assert.True((await service.CreateByAdminAsync(coach.Id, unassigned.Id, start, 50, null)).Succeeded);
        Assert.True((await service.CreateByAdminAsync(coach.Id, assigned.Id, start.AddHours(2), 50, null)).Succeeded);

        Assert.Equal(coach.Id, (await db.MemberProfiles.FindAsync(unassigned.Id))!.AssignedTrainerId);
        Assert.Equal(other.Id, (await db.MemberProfiles.FindAsync(assigned.Id))!.AssignedTrainerId);
    }

    [Fact]
    public async Task Checkout_StartsWithTheMembersNameAndPhone()
    {
        await using var db = Db();
        var member = Member("selin", "Selin", "Kaya");
        member.ApplicationUser.PhoneNumber = "0555 000 1234";
        db.MemberProfiles.Add(member);
        await db.SaveChangesAsync();

        var panel = await new MemberCartQueryService(db, Options.Create(new IyzicoOptions()), Options.Create(new ClubPickupOptions()))
            .BuildPanelAsync(member.ApplicationUserId);

        Assert.Equal("Selin Kaya", panel.CheckoutInput.FullName);
        Assert.Equal("0555 000 1234", panel.CheckoutInput.PhoneNumber);
    }

    [Fact]
    public async Task ClassSchedule_ShowsTheLevelInTurkish()
    {
        await using var db = Db();
        db.ClassSessions.Add(new ClassSession
        {
            StartsAtUtc = ClubTime.ToUtc(ClubTime.Today.AddDays(1).AddHours(18)),
            Status = ClassSessionStatus.Scheduled,
            GroupClass = new GroupClass
            {
                Name = "Bootcamp", DurationMinutes = 50, Capacity = 10, IsActive = true,
                DifficultyLevel = ClassDifficultyLevel.AllLevels, CreditCategory = LessonCategory.Performance,
                Trainer = new Trainer { FirstName = "Deniz", LastName = "Arslan", Specialty = "Functional" }
            }
        });
        await db.SaveChangesAsync();

        var schedule = await new MemberClassScheduleService(db).GetAsync(null, new(), ClubTime.ToUtc(ClubTime.Today.AddHours(8)));

        Assert.Equal("Tüm seviyeler", Assert.Single(schedule.Sessions).DifficultyLevel);
    }

    [Fact]
    public void AdminPayment_DefaultsToCash()
    {
        Assert.Equal(PaymentMethod.Cash, new ManualPaymentInputViewModel().Method);
    }

    private static MemberProfile Member(string login, string firstName, string lastName) => new()
    {
        ApplicationUser = new ApplicationUser { UserName = $"{login}@test.local", Email = $"{login}@test.local", FirstName = firstName, LastName = lastName },
        MembershipPackage = new MembershipPackage { Code = MembershipPackageCode.Pro, Name = "Pro", Audience = "Test", Description = "Test", WeeklyClassLimit = 4 }
    };

    private static ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
