using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Data.Seed;
using NO23.Web.Domain.Enums;
using NO23.Web.Extensions;
using NO23.Web.Services;
using NO23.Web.ViewModels.Admin;

namespace NO23.Web.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = ApplicationRoles.Admin)]
public class PersonalTrainingRequestsController(
    ApplicationDbContext dbContext,
    PersonalTrainingRequestService personalTrainingRequestService,
    UserNotificationRealtimeService notificationService) : Controller
{
    public async Task<IActionResult> Index(int page = 1, string? query = null, string? state = null)
    {
        query = query?.Trim();
        if (!ModelState.IsValid || query?.Length > 80) return BadRequest();
        var source = dbContext.PersonalTrainingRequests.AsNoTracking().AsQueryable();
        ViewBag.OverallCount = await source.CountAsync();
        ViewBag.PendingCount = await source.CountAsync(x => x.Status == PersonalTrainingRequestStatus.Pending);
        if (!string.IsNullOrEmpty(state))
        {
            if (!Enum.TryParse<PersonalTrainingRequestStatus>(state, true, out var status) || !Enum.IsDefined(status)) return BadRequest();
            source = source.Where(x => x.Status == status);
            state = status.ToString();
        }
        if (!string.IsNullOrEmpty(query))
        {
            var term = query.ToLower(System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));
            var emailTerm = query.ToLowerInvariant();
            int.TryParse(query.TrimStart('#'), out var id);
            source = source.Where(x => x.Id == id ||
                (x.MemberProfile.ApplicationUser.FirstName + " " + x.MemberProfile.ApplicationUser.LastName).Replace("I", "ı").Replace("İ", "i").ToLower().Contains(term) ||
                (x.MemberProfile.ApplicationUser.Email != null && x.MemberProfile.ApplicationUser.Email.ToLower().Contains(emailTerm)) ||
                (x.MemberProfile.ApplicationUser.PhoneNumber != null && x.MemberProfile.ApplicationUser.PhoneNumber.Contains(query)));
        }
        var navigation = new NO23.Web.ViewModels.ListNavigationViewModel(await source.CountAsync(), page, query, state,
            Enum.GetValues<PersonalTrainingRequestStatus>().Select(x => new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem(x.GetDisplayName(), x.ToString())).ToArray());
        ViewData["ListNavigation"] = navigation;
        var rows = await source
            .OrderByDescending(request =>
                request.Status == PersonalTrainingRequestStatus.Pending)
            .ThenByDescending(request => request.CreatedAtUtc)
            .ThenByDescending(request => request.Id)
            .Skip(navigation.Skip).Take(NO23.Web.ViewModels.ListNavigationViewModel.PageSize)
            .Select(request => new
            {
                request.Id,
                MemberName =
                    ((request.MemberProfile.ApplicationUser.FirstName ?? "") + " " +
                     (request.MemberProfile.ApplicationUser.LastName ?? "")).Trim(),
                MemberEmail = request.MemberProfile.ApplicationUser.Email ?? "",
                TrainerName = request.Trainer.FirstName + " " + request.Trainer.LastName,
                request.PreferredDate,
                request.PreferredTimeWindow,
                request.ScheduledAtUtc,
                request.Status,
                request.CreatedAtUtc
            })
            .ToListAsync();

        var requests = rows
            .Select(request => new PersonalTrainingRequestListItemViewModel
            {
                Id = request.Id,
                MemberName = string.IsNullOrWhiteSpace(request.MemberName)
                    ? request.MemberEmail
                    : request.MemberName,
                MemberEmail = request.MemberEmail,
                TrainerName = request.TrainerName,
                PreferredDate = request.PreferredDate,
                PreferredTimeWindow = request.PreferredTimeWindow,
                ScheduledAtUtc = request.ScheduledAtUtc,
                Status = request.Status.GetDisplayName(),
                IsPending = request.Status == PersonalTrainingRequestStatus.Pending,
                CreatedAtUtc = request.CreatedAtUtc
            })
            .ToList();

        return View(requests);
    }

    public async Task<IActionResult> Edit(int id)
    {
        var model = await BuildFormModelAsync(id);

        if (model is null)
        {
            return NotFound();
        }

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, PersonalTrainingRequestFormViewModel model)
    {
        if (id != model.Id)
        {
            return BadRequest();
        }

        if (!ModelState.IsValid)
        {
            return View(await RebuildFormModelAsync(id, model));
        }

        var previousRequestState = await dbContext.PersonalTrainingRequests
                .AsNoTracking()
                .Where(request => request.Id == id)
                .Select(request => new
                {
                    request.Status,
                    request.ScheduledAtUtc
                })
                .SingleOrDefaultAsync();

        if (previousRequestState is null)
        {
            return NotFound();
        }

        var result = await personalTrainingRequestService.UpdateByAdminAsync(
            id,
            model.Status,
            model.ScheduledAtLocal,
            model.AdminNote,
            User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "admin");

        if (result.Succeeded)
        {
            var requestContext = await dbContext
                    .PersonalTrainingRequests
                    .AsNoTracking()
                    .Where(request => request.Id == model.Id)
                    .Select(request => new
                    {
                        MemberUserId = request.MemberProfile.ApplicationUserId,

                        TrainerName =
                            request.Trainer.FirstName +
                            " " +
                            request.Trainer.LastName,

                        TrainerUserId = request.Trainer.ApplicationUserId,

                        MemberName =
                            ((request.MemberProfile.ApplicationUser.FirstName ?? "") +
                            " " +
                            (request.MemberProfile.ApplicationUser.LastName ?? ""))
                                .Trim(),

                        MemberEmail = request.MemberProfile.ApplicationUser.Email ?? "",

                        request.Status,
                        request.ScheduledAtUtc,
                        request.TrainerNote
                    })
                    .SingleAsync();

            var wasRescheduled =
                previousRequestState.Status ==
                    PersonalTrainingRequestStatus.Scheduled &&
                requestContext.Status ==
                    PersonalTrainingRequestStatus.Scheduled &&
                previousRequestState.ScheduledAtUtc !=
                    requestContext.ScheduledAtUtc;

            var wasCancelled =
                previousRequestState.Status ==
                    PersonalTrainingRequestStatus.Scheduled &&
                requestContext.Status ==
                    PersonalTrainingRequestStatus.Cancelled;

            if (wasRescheduled)
            {
                var scheduledText =
                    requestContext.ScheduledAtUtc
                        ?.ToClubTime()
                        .ToString("dd.MM.yyyy HH:mm");

                await notificationService.CreateAndPublishAsync(
                    requestContext.MemberUserId,
                    UserNotificationType.PersonalTrainingRescheduled,
                    "Birebir randevun değiştirildi",
                    scheduledText is null
                        ? $"{requestContext.TrainerName} ile birebir randevunun zamanı değiştirildi."
                        : $"{requestContext.TrainerName} ile birebir randevun {scheduledText} olarak güncellendi.",
                    "/Member/Reservations#personal-training",
                    model.Id);
                if (!string.IsNullOrWhiteSpace(requestContext.TrainerUserId))
                    {
                        var memberDisplayName = string.IsNullOrWhiteSpace(requestContext.MemberName)
                                ? requestContext.MemberEmail
                                : requestContext.MemberName;

                        await notificationService.CreateAndPublishAsync(
                            requestContext.TrainerUserId,
                            UserNotificationType.PersonalTrainingRescheduled,
                            "Birebir randevun değiştirildi",
                            scheduledText is null
                                ? $"{memberDisplayName} ile planlanmış birebir randevunun zamanı yönetici tarafından değiştirildi."
                                : $"{memberDisplayName} ile birebir randevun {scheduledText} olarak güncellendi.",
                            "/Trainer/PersonalTrainingRequests",
                            model.Id);
                    }
            }
            else if (wasCancelled)
            {
                await notificationService.CreateAndPublishAsync(
                    requestContext.MemberUserId,
                    UserNotificationType.PersonalTrainingCancelled,
                    "Birebir randevun iptal edildi",
                    $"{requestContext.TrainerName} ile planlanmış birebir randevun iptal edildi.",
                    "/Member/Reservations#personal-training",
                    model.Id);

                if (!string.IsNullOrWhiteSpace(requestContext.TrainerUserId))
                    {
                        var memberDisplayName =
                            string.IsNullOrWhiteSpace(
                                requestContext.MemberName)
                                ? requestContext.MemberEmail
                                : requestContext.MemberName;

                        await notificationService.CreateAndPublishAsync(
                            requestContext.TrainerUserId,
                            UserNotificationType.PersonalTrainingCancelled,
                            "Birebir randevun iptal edildi",
                            $"{memberDisplayName} ile planlanmış birebir randevun yönetici tarafından iptal edildi.",
                            "/Trainer/PersonalTrainingRequests",
                            model.Id);
                    }
            }
            else if (
                requestContext.Status ==
                PersonalTrainingRequestStatus.Completed)
            {
                await notificationService.CreateAndPublishAsync(
                    requestContext.MemberUserId,
                    UserNotificationType.PersonalTrainingCompleted,
                    "Birebir antrenmanın tamamlandı",
                    "Birebir antrenman randevun tamamlandı.",
                    "/Member/Reservations#personal-training",
                    model.Id);
            }

            if (wasRescheduled ||
                wasCancelled ||
                requestContext.Status ==
                    PersonalTrainingRequestStatus.Completed)
            {
                await notificationService
                    .PublishPersonalTrainingChangedAsync(
                        requestContext.MemberUserId,
                        model.Id,
                        requestContext.Status,
                        requestContext.ScheduledAtUtc,
                        requestContext.TrainerName,
                        requestContext.TrainerNote);
            }
        }

        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.ErrorMessage ?? "İşlem gerçekleştirilemedi.");
            return View(await RebuildFormModelAsync(id, model));
        }

        return RedirectToAction(nameof(Index));
    }

    private async Task<PersonalTrainingRequestFormViewModel?> BuildFormModelAsync(int id)
    {
        var request = await dbContext.PersonalTrainingRequests
            .AsNoTracking()
            .Include(item => item.MemberProfile)
            .ThenInclude(member => member.ApplicationUser)
            .Include(item => item.Trainer)
            .FirstOrDefaultAsync(item => item.Id == id);

        if (request is null)
        {
            return null;
        }

        var memberName =
            $"{request.MemberProfile.ApplicationUser.FirstName} {request.MemberProfile.ApplicationUser.LastName}"
                .Trim();
        var memberEmail = request.MemberProfile.ApplicationUser.Email ?? "";

        return new PersonalTrainingRequestFormViewModel
        {
            Id = request.Id,
            MemberName = string.IsNullOrWhiteSpace(memberName) ? memberEmail : memberName,
            MemberEmail = memberEmail,
            TrainerName = request.Trainer.FirstName + " " + request.Trainer.LastName,
            TrainerIsActive = request.Trainer.IsActive,
            PreferredDate = request.PreferredDate,
            PreferredTimeWindow = request.PreferredTimeWindow,
            GoalNote = request.GoalNote,
            CurrentStatus = request.Status,
            CurrentStatusDisplayName = request.Status.GetDisplayName(),
            Status = request.Status,
            ScheduledAtLocal = request.ScheduledAtUtc?.ToClubTime(),
            TrainerNote = request.TrainerNote,
            AdminNote = request.AdminNote,
            CreatedAtUtc = request.CreatedAtUtc,
            UpdatedAtUtc = request.UpdatedAtUtc,
            CanPlan = request.Trainer.IsActive ||
                request.Status == PersonalTrainingRequestStatus.Scheduled
        };
    }

    private async Task<PersonalTrainingRequestFormViewModel> RebuildFormModelAsync(
        int id,
        PersonalTrainingRequestFormViewModel postedModel)
    {
        var model = await BuildFormModelAsync(id);

        if (model is null)
        {
            return postedModel;
        }

        return new PersonalTrainingRequestFormViewModel
        {
            Id = model.Id,
            MemberName = model.MemberName,
            MemberEmail = model.MemberEmail,
            TrainerName = model.TrainerName,
            TrainerIsActive = model.TrainerIsActive,
            PreferredDate = model.PreferredDate,
            PreferredTimeWindow = model.PreferredTimeWindow,
            GoalNote = model.GoalNote,
            CurrentStatus = model.CurrentStatus,
            CurrentStatusDisplayName = model.CurrentStatusDisplayName,
            Status = postedModel.Status,
            ScheduledAtLocal = postedModel.ScheduledAtLocal,
            TrainerNote = model.TrainerNote,
            AdminNote = postedModel.AdminNote,
            CreatedAtUtc = model.CreatedAtUtc,
            UpdatedAtUtc = model.UpdatedAtUtc,
            CanPlan = model.CanPlan
        };
    }
}
