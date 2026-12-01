using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Areas.Admin.Controllers;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Domain.Enums;
using NO23.Web.Infrastructure.Identity;
using NO23.Web.Services;
using NO23.Web.ViewModels.Admin;

namespace NO23.Tests;

// Calendar and credit fixes: an earlier end date, package changes, handing a trainer's work over, and
// deleting a member who still owes money.
public class CalendarCreditFixesTests
{
    [Fact]
    public async Task EarlierEnd_FindsAndCancelsLaterLessonsAndBookings_GivingCreditsBack()
    {
        await using var db = Db();
        var (member, trainer, lesson, session) = await SeedAsync(db);
        var endUtc = DateTime.UtcNow.AddHours(1);

        var later = await MembershipEndChange.AfterAsync(db, member.Id, endUtc);
        Assert.Equal((1, 1), (later.Lessons.Count, later.Reservations.Count));
        var groupBefore = GroupRemaining(member);

        Assert.Null(await MembershipEndChange.CancelAsync(db, later, "admin"));

        Assert.Equal(PersonalTrainingSessionStatus.Cancelled, lesson.Status);
        Assert.Equal(ClassReservationStatus.Cancelled, (await db.ClassReservations.SingleAsync()).Status);
        Assert.Equal(groupBefore + 1, GroupRemaining(member));
        Assert.Equal(0, (await MembershipEndChange.AfterAsync(db, member.Id, endUtc)).Count);
        _ = trainer; _ = session;
    }

    [Fact]
    public async Task MemberEdit_AsksBeforeCancelling_AndAPackageChangeMustSayWhatItIs()
    {
        await using var db = Db();
        var (member, _, lesson, _) = await SeedAsync(db);
        var earlierEnd = await MembersController(db).Edit(member.Id, EditModel(member, endsOn: DateOnly.FromDateTime(ClubTime.Today)));
        var otherVariantId = await db.ServicePackageVariants.Where(item => item.Id != member.ServicePackageVariantId).Select(item => item.Id).SingleAsync();
        var packageChange = await MembersController(db).Edit(member.Id, EditModel(member, variantId: otherVariantId));

        var view = Assert.IsType<ViewResult>(earlierEnd);
        var errors = string.Join(" | ", view.ViewData.ModelState.SelectMany(entry => entry.Value!.Errors.Select(error => $"{entry.Key}: {error.ErrorMessage}")));
        Assert.Contains("CancelBookingsAfterEnd: Yeni bitiş tarihinden sonra 1 birebir ders ve 1 grup rezervasyonu var", errors);
        Assert.Equal(PersonalTrainingSessionStatus.Scheduled, lesson.Status);
        var packageView = Assert.IsType<ViewResult>(packageChange);
        var packageErrors = string.Join(" | ", packageView.ViewData.ModelState.SelectMany(entry => entry.Value!.Errors.Select(error => $"{entry.Key}: {error.ErrorMessage}")));
        Assert.Contains("PackageChange: Paketi değiştiriyorsunuz", packageErrors);
        Assert.Equal(1, await db.Orders.CountAsync());
    }

    [Fact]
    public async Task TrainerHandover_MovesEverything_OrNothingWhenTheNewTrainerIsBusy()
    {
        await using var db = Db();
        var (member, from, lesson, session) = await SeedAsync(db);
        var to = new Trainer { FirstName = "Ece", LastName = "Kaya", Specialty = "Pilates", IsActive = true };
        var otherMember = Member("efe", "Efe", "Toru");
        db.AddRange(to, otherMember);
        var request = new PersonalTrainingRequest { MemberProfile = member, Trainer = from, PreferredDate = DateOnly.FromDateTime(ClubTime.Today.AddDays(5)), PreferredTimeWindow = "16:00 - 20:00" };
        db.PersonalTrainingRequests.Add(request);
        // The new trainer already teaches at the same time as the lesson.
        var clash = new PersonalTrainingSession { Trainer = to, MemberProfile = otherMember, StartsAtUtc = lesson.StartsAtUtc.AddMinutes(20), DurationMinutes = 50 };
        db.PersonalTrainingSessions.Add(clash);
        await db.SaveChangesAsync();

        var workload = await TrainerHandover.UpcomingAsync(db, from.Id, DateTime.UtcNow);
        var refused = await TrainerHandover.TransferAsync(db, from.Id, to.Id, "admin", DateTime.UtcNow);

        Assert.Equal((1, 1, 1, 1), (workload.Lessons, workload.GroupSessions, workload.AssignedMembers, workload.OpenRequests));
        Assert.False(refused.Succeeded);
        Assert.Contains("çakışma", refused.Message);
        Assert.Equal(from.Id, lesson.TrainerId);

        clash.Status = PersonalTrainingSessionStatus.Cancelled;
        await db.SaveChangesAsync();
        var moved = await TrainerHandover.TransferAsync(db, from.Id, to.Id, "admin", DateTime.UtcNow);

        Assert.True(moved.Succeeded, moved.Message);
        Assert.Equal((to.Id, to.Id, to.Id, to.Id), (lesson.TrainerId, session.GroupClass.TrainerId, member.AssignedTrainerId!.Value, request.TrainerId));
        Assert.Contains("Antrenör değişti", (await db.Set<PersonalTrainingSessionHistory>().SingleAsync()).Note);
        Assert.False((await TrainerHandover.UpcomingAsync(db, from.Id, DateTime.UtcNow)).HasUpcomingClasses);
    }

    [Fact]
    public async Task TrainerWithUpcomingLessons_CannotBeMadeInactive()
    {
        await using var db = Db();
        var (_, trainer, _, _) = await SeedAsync(db);
        var controller = new TrainersController(db, null!, null!, null!) { TempData = TempData() };

        var result = await controller.Edit(trainer.Id, new TrainerFormViewModel
        {
            Id = trainer.Id, FirstName = trainer.FirstName, LastName = trainer.LastName, Specialty = trainer.Specialty, IsActive = false
        });

        var view = Assert.IsType<ViewResult>(result);
        Assert.Contains("1 birebir dersi ve 1 grup dersi seansı var", view.ViewData.ModelState[nameof(TrainerFormViewModel.IsActive)]!.Errors.Single().ErrorMessage);
        Assert.True(trainer.IsActive);
    }

    [Fact]
    public async Task MemberWhoStillOwesMoney_CannotBeDeleted()
    {
        await using var db = Db();
        var (member, _, _, _) = await SeedAsync(db);
        var controller = MembersController(db);

        var result = await controller.DeleteConfirmed(member.Id);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Delete", redirect.ActionName);
        Assert.Contains("1.000,00 ₺ ödenmemiş taksiti var", (string)controller.TempData["ErrorMessage"]!, StringComparison.Ordinal);
        Assert.Single(db.MemberProfiles);
    }

    private static async Task<(MemberProfile Member, Trainer Trainer, PersonalTrainingSession Lesson, ClassSession Session)> SeedAsync(ApplicationDbContext db)
    {
        var package = new ServicePackage { Name = "Üyelik", Slug = "uyelik", Category = ServicePackageCategory.Membership, IsActive = true };
        var variant = new ServicePackageVariant { Name = "3 Ay", ServicePackage = package, DurationMonths = 3, TotalPrice = 3000, IsActive = true, PersonalTrainingSessionCount = 4, PerformanceClassCreditCount = 4 };
        var second = new ServicePackageVariant { Name = "6 Ay", ServicePackage = package, DurationMonths = 6, TotalPrice = 5000, IsActive = true, PersonalTrainingSessionCount = 8, PerformanceClassCreditCount = 8 };
        var trainer = new Trainer { FirstName = "Deniz", LastName = "Arslan", Specialty = "PT", IsActive = true };
        var member = Member("selin", "Selin", "Kaya");
        member.ServicePackageVariant = variant;
        member.AssignedTrainer = trainer;
        member.MembershipStartsAtUtc = DateTime.UtcNow.AddDays(-1);
        member.MembershipEndsAtUtc = MemberPackageEntitlement.EndOfClubDay(DateTime.UtcNow.AddDays(60));
        member.NationalIdentityNumber = "10000000146";
        member.BirthDate = new DateOnly(1990, 1, 1);
        CategoryCreditService.Initialize(member, variant, "test");
        var groupClass = new GroupClass { Name = "Bootcamp", Trainer = trainer, CreditCategory = LessonCategory.Performance, DurationMinutes = 50, Capacity = 10 };
        var session = new ClassSession { GroupClass = groupClass, StartsAtUtc = DateTime.UtcNow.AddDays(3) };
        var lesson = new PersonalTrainingSession { Trainer = trainer, MemberProfile = member, StartsAtUtc = DateTime.UtcNow.AddDays(2), DurationMinutes = 50 };
        var order = new Order { OrderNumber = "NO23-PK-1", MemberProfile = member, IsManualPayment = true, Status = OrderStatus.Confirmed, Total = 3000 };
        order.PaymentInstallments.Add(new() { Number = 1, Amount = 2000, DueDate = DateOnly.FromDateTime(ClubTime.Today), PaidOn = DateOnly.FromDateTime(ClubTime.Today) });
        order.PaymentInstallments.Add(new() { Number = 2, Amount = 1000, DueDate = DateOnly.FromDateTime(ClubTime.Today.AddMonths(1)) });
        db.AddRange(second, member, session, lesson, order);
        await db.SaveChangesAsync();
        Assert.True((await new ClassReservationService(db).ReserveAsync(member.ApplicationUserId, session.Id, byStaff: true)).Succeeded);
        return (member, trainer, lesson, session);
    }

    private static MemberEditViewModel EditModel(MemberProfile member, DateOnly? endsOn = null, int? variantId = null) => new()
    {
        Id = member.Id, FirstName = member.ApplicationUser.FirstName!, LastName = member.ApplicationUser.LastName!,
        NationalIdentityNumber = member.NationalIdentityNumber!, BirthDate = member.BirthDate,
        ServicePackageVariantId = variantId ?? member.ServicePackageVariantId,
        MembershipEndsOn = endsOn ?? DateOnly.FromDateTime(ClubTime.ToLocal(member.MembershipEndsAtUtc!.Value)),
        RemainingClassCredits = member.RemainingClassCredits, AssignedTrainerId = member.AssignedTrainerId
    };

    private static int GroupRemaining(MemberProfile member) =>
        member.LessonAccounts.Single(account => account.PeriodId == member.LessonPeriodId && account.Category == LessonCategory.Performance).Remaining;

    private static MembersController MembersController(ApplicationDbContext db) => new(db, null!, TestMembershipModule.CreateDirectory(db))
    {
        ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "admin-1")], "test")) }
        },
        TempData = TempData()
    };

    private static TempDataDictionary TempData() => new(new DefaultHttpContext(), new MemoryTempData());

    private static MemberProfile Member(string login, string firstName, string lastName) => new()
    {
        ApplicationUser = new ApplicationUser
        {
            UserName = MemberLoginName.BuildUserName(firstName, lastName), Email = $"{login}@test.local", FirstName = firstName, LastName = lastName
        },
        MembershipPackage = new MembershipPackage { Code = MembershipPackageCode.Pro, Name = "Pro", Audience = "Test", Description = "Test" }
    };

    private static ApplicationDbContext Db() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private sealed class MemoryTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
