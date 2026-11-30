using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NO23.Web.Areas.Admin.Controllers;
using NO23.Web.Data;
using NO23.Web.Domain.Entities;
using NO23.Web.Infrastructure.Validation;

namespace NO23.Tests;

public class GuardianAndTrainerPasswordTests
{
    private static readonly DateOnly Today = new(2026, 11, 30);

    [Fact]
    public void Guardian_IsRequiredOnlyUnder18()
    {
        var child = new DateOnly(2016, 5, 1);
        var almostAdult = Today.AddYears(-18).AddDays(1);
        var adult = Today.AddYears(-18);

        Assert.Equal(["GuardianName", "GuardianPhone"],
            GuardianValidation.GetErrors(child, null, " ", Today).Select(error => error.Field));
        Assert.Equal(["GuardianPhone"], GuardianValidation.GetErrors(almostAdult, "Ayşe Toru", null, Today).Select(error => error.Field));
        Assert.Empty(GuardianValidation.GetErrors(child, "Ayşe Toru", "0555 111 22 33", Today));
        Assert.Empty(GuardianValidation.GetErrors(adult, null, null, Today));
        Assert.Empty(GuardianValidation.GetErrors(null, null, null, Today));
    }

    [Fact]
    public async Task AdminCanSetANewPasswordForATrainer()
    {
        await using var provider = Services();
        var db = provider.GetRequiredService<ApplicationDbContext>();
        var manager = provider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser { UserName = "coach@test.local", Email = "coach@test.local" };
        Assert.True((await manager.CreateAsync(user, "Antrenör23+")).Succeeded);
        await manager.AccessFailedAsync(user);
        var trainer = new Trainer { FirstName = "Yunus", LastName = "Akçay", Specialty = "PT", ApplicationUser = user };
        db.Trainers.Add(trainer);
        await db.SaveChangesAsync();
        var controller = Controller(db, manager);

        var form = Assert.IsType<ViewResult>(await controller.ResetPassword(trainer.Id));
        Assert.Equal("Yunus Akçay", Assert.IsType<NO23.Web.ViewModels.Admin.MemberPasswordResetViewModel>(form.Model).MemberName);
        var result = await controller.ResetPassword(trainer.Id, new() { Id = trainer.Id, Password = "Yeni2026+", ConfirmPassword = "Yeni2026+" });

        Assert.IsType<RedirectToActionResult>(result);
        Assert.False(await manager.CheckPasswordAsync(user, "Antrenör23+"));
        Assert.True(await manager.CheckPasswordAsync(user, "Yeni2026+"));
        Assert.Equal(0, await manager.GetAccessFailedCountAsync(user));
        Assert.DoesNotContain("Yeni2026+", controller.TempData.Values.OfType<string>());
    }

    [Fact]
    public async Task TrainerReset_KeepsTheOldPasswordWhenTheNewOneIsInvalid()
    {
        await using var provider = Services();
        var db = provider.GetRequiredService<ApplicationDbContext>();
        var manager = provider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser { UserName = "coach@test.local", Email = "coach@test.local" };
        Assert.True((await manager.CreateAsync(user, "Antrenör23+")).Succeeded);
        var trainer = new Trainer { FirstName = "Yunus", LastName = "Akçay", Specialty = "PT", ApplicationUser = user };
        var noAccount = new Trainer { FirstName = "Hesapsız", LastName = "Hoca", Specialty = "PT" };
        db.Trainers.AddRange(trainer, noAccount);
        await db.SaveChangesAsync();
        var controller = Controller(db, manager);

        Assert.IsType<ViewResult>(await controller.ResetPassword(trainer.Id, new() { Id = trainer.Id, Password = "zayıf", ConfirmPassword = "zayıf" }));
        Assert.IsType<ViewResult>(await controller.ResetPassword(trainer.Id, new() { Id = trainer.Id, Password = "Yeni2026+", ConfirmPassword = "Farklı2026+" }));
        Assert.True(await manager.CheckPasswordAsync(user, "Antrenör23+"));
        Assert.IsType<NotFoundResult>(await controller.ResetPassword(noAccount.Id));
        Assert.IsType<BadRequestResult>(await controller.ResetPassword(trainer.Id, new() { Id = trainer.Id + 1 }));
    }

    private static ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddLogging(); services.AddDataProtection();
        services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        services.AddIdentityCore<ApplicationUser>().AddEntityFrameworkStores<ApplicationDbContext>().AddDefaultTokenProviders()
            .AddErrorDescriber<TurkishIdentityErrorDescriber>();
        services.RemoveAll<IPasswordValidator<ApplicationUser>>();
        services.AddScoped<IPasswordValidator<ApplicationUser>, UnicodePasswordValidator>();
        return services.BuildServiceProvider();
    }

    private static TrainersController Controller(ApplicationDbContext db, UserManager<ApplicationUser> manager)
    {
        var context = new DefaultHttpContext();
        return new TrainersController(db, manager, new NoEmail(), null!)
        {
            ControllerContext = new() { HttpContext = context },
            TempData = new TempDataDictionary(context, new MemoryTempData())
        };
    }

    private sealed class NoEmail : IEmailSender
    {
        public Task SendEmailAsync(string email, string subject, string htmlMessage) => Task.CompletedTask;
    }

    private sealed class MemoryTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
