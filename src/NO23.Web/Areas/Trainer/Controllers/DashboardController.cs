using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;
using NO23.Web.Data.Seed;
using NO23.Web.Domain.Enums;
using NO23.Web.Extensions;
using NO23.Web.Services;
using NO23.Web.ViewModels.TrainerPanel;

namespace NO23.Web.Areas.Trainer.Controllers;

[Area("Trainer")]
[Authorize(Roles = ApplicationRoles.Trainer)]
public class DashboardController(ApplicationDbContext dbContext)
    : Controller
{
    public async Task<IActionResult> Index()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (string.IsNullOrWhiteSpace(userId))
        {
            return Challenge();
        }

        var trainer = await dbContext.Trainers
            .AsNoTracking()
            .Where(item => item.ApplicationUserId == userId)
            .Select(item => new
            {
                item.Id,
                item.FirstName,
                item.LastName,
                item.Specialty
            })
            .FirstOrDefaultAsync();

        if (trainer is null)
        {
            return Forbid();
        }

        var nowUtc = DateTime.UtcNow;
        var todayLocal = ClubTime.Now.Date;
        var monthStartUtc = ClubTime.ToUtc(new DateTime(todayLocal.Year, todayLocal.Month, 1));
        var weekStartUtc = ClubTime.ToUtc(todayLocal.AddDays(-(((int)todayLocal.DayOfWeek + 6) % 7)));

        var pendingRequestCount =
            await dbContext.PersonalTrainingRequests
                .AsNoTracking()
                .CountAsync(request =>
                    request.TrainerId == trainer.Id &&
                    request.Status ==
                    PersonalTrainingRequestStatus.Pending);

        // Every planned one-to-one lesson on the trainer's calendar, however it was created
        // (admin or trainer calendar, weekly program or an accepted member request).
        var upcomingPersonalTrainingCount =
            await dbContext.PersonalTrainingSessions
                .AsNoTracking()
                .CountAsync(session =>
                    session.TrainerId == trainer.Id &&
                    (session.Status == PersonalTrainingSessionStatus.Scheduled ||
                        session.Status == PersonalTrainingSessionStatus.Postponed) &&
                    session.StartsAtUtc >= nowUtc);

        var activeGroupClassCount =
            await dbContext.GroupClasses
                .AsNoTracking()
                .CountAsync(groupClass =>
                    groupClass.TrainerId == trainer.Id &&
                    groupClass.IsActive);

        var upcomingClassSessionCount =
            await dbContext.ClassSessions
                .AsNoTracking()
                .CountAsync(session =>
                    session.GroupClass.TrainerId == trainer.Id &&
                    session.GroupClass.IsActive &&
                    session.Status == ClassSessionStatus.Scheduled &&
                    session.StartsAtUtc >= nowUtc);

        var completedGroupThisMonth =
            await dbContext.ClassSessions.AsNoTracking().CountAsync(session =>
                session.GroupClass.TrainerId == trainer.Id && session.Status == ClassSessionStatus.Completed &&
                session.StartsAtUtc >= monthStartUtc && session.StartsAtUtc <= nowUtc);
        var completedPersonalThisMonth =
            await dbContext.PersonalTrainingSessions.AsNoTracking().CountAsync(session =>
                session.TrainerId == trainer.Id && session.Status == PersonalTrainingSessionStatus.Completed &&
                session.StartsAtUtc >= monthStartUtc && session.StartsAtUtc <= nowUtc);

        var completedGroupThisWeek =
            await dbContext.ClassSessions.AsNoTracking().CountAsync(session =>
                session.GroupClass.TrainerId == trainer.Id && session.Status == ClassSessionStatus.Completed &&
                session.StartsAtUtc >= weekStartUtc && session.StartsAtUtc <= nowUtc);
        var completedPersonalThisWeek =
            await dbContext.PersonalTrainingSessions.AsNoTracking().CountAsync(session =>
                session.TrainerId == trainer.Id && session.Status == PersonalTrainingSessionStatus.Completed &&
                session.StartsAtUtc >= weekStartUtc && session.StartsAtUtc <= nowUtc);

        var requestRows =
            await dbContext.PersonalTrainingRequests
                .AsNoTracking()
                .Where(request =>
                    request.TrainerId == trainer.Id)
                .OrderByDescending(request =>
                    request.Status ==
                    PersonalTrainingRequestStatus.Pending)
                .ThenByDescending(request =>
                    request.CreatedAtUtc)
                .Take(5)
                .Select(request => new
                {
                    request.Id,
                    MemberFirstName =
                        request.MemberProfile.ApplicationUser.FirstName,
                    MemberLastName =
                        request.MemberProfile.ApplicationUser.LastName,
                    MemberEmail =
                        request.MemberProfile.ApplicationUser.Email,
                    request.PreferredDate,
                    request.PreferredTimeWindow,
                    request.GoalNote,
                    request.Status,
                    request.ScheduledAtUtc,
                    request.CreatedAtUtc
                })
                .ToListAsync();

        var recentRequests = requestRows
            .Select(request =>
            {
                var memberName =
                    $"{request.MemberFirstName} {request.MemberLastName}"
                        .Trim();

                var memberEmail =
                    request.MemberEmail ?? string.Empty;

                return new
                    TrainerPersonalTrainingRequestListItemViewModel
                    {
                        Id = request.Id,
                        MemberName =
                            string.IsNullOrWhiteSpace(memberName)
                                ? memberEmail
                                : memberName,
                        MemberEmail = memberEmail,
                        PreferredDate = request.PreferredDate,
                        PreferredTimeWindow =
                            request.PreferredTimeWindow,
                        GoalNote = request.GoalNote,
                        Status = request.Status,
                        StatusDisplayName =
                            request.Status.GetDisplayName(),
                        ScheduledAtUtc =
                            request.ScheduledAtUtc,
                        CreatedAtUtc =
                            request.CreatedAtUtc
                    };
            })
            .ToList();

        var sessionRows =
            await dbContext.ClassSessions
                .AsNoTracking()
                .Where(session =>
                    session.GroupClass.TrainerId == trainer.Id &&
                    session.GroupClass.IsActive &&
                    session.Status ==
                    ClassSessionStatus.Scheduled &&
                    session.StartsAtUtc >= nowUtc)
                .OrderBy(session => session.StartsAtUtc)
                .Take(5)
                .Select(session => new
                {
                    session.Id,
                    ClassName = session.GroupClass.Name,
                    session.StartsAtUtc,
                    session.GroupClass.DurationMinutes,
                    Capacity =
                        session.CapacityOverride ??
                        session.GroupClass.Capacity,
                    ReservedCount =
                        session.Reservations.Count(reservation =>
                            reservation.Status ==
                            ClassReservationStatus.Reserved),
                    session.Status
                })
                .ToListAsync();

        var personalRows = await dbContext.PersonalTrainingSessions
            .AsNoTracking()
            .Where(session =>
                session.TrainerId == trainer.Id &&
                (session.Status == PersonalTrainingSessionStatus.Scheduled ||
                    session.Status == PersonalTrainingSessionStatus.Postponed) &&
                session.StartsAtUtc >= nowUtc)
            .OrderBy(session => session.StartsAtUtc)
            .Take(5)
            .Select(session => new
            {
                session.Id,
                session.StartsAtUtc,
                session.DurationMinutes,
                session.Status,
                FirstName = session.MemberProfile.ApplicationUser.FirstName,
                LastName = session.MemberProfile.ApplicationUser.LastName
            })
            .ToListAsync();

        // Group classes and one-to-one lessons together, soonest first.
        var upcomingSessions = sessionRows
            .Select(session =>
                new TrainerClassSessionListItemViewModel
                {
                    SessionId = session.Id,
                    ClassName = session.ClassName,
                    StartsAtUtc = session.StartsAtUtc,
                    DurationMinutes =
                        session.DurationMinutes,
                    Capacity = session.Capacity,
                    ReservedCount =
                        session.ReservedCount,
                    StatusDisplayName =
                        session.Status.GetDisplayName()
                })
            .Concat(personalRows.Select(session =>
                new TrainerClassSessionListItemViewModel
                {
                    SessionId = session.Id,
                    IsPersonal = true,
                    ClassName = $"Birebir · {$"{session.FirstName} {session.LastName}".Trim()}",
                    StartsAtUtc = session.StartsAtUtc,
                    DurationMinutes = session.DurationMinutes,
                    Capacity = 1,
                    ReservedCount = 1,
                    StatusDisplayName = session.Status.GetDisplayName()
                }))
            .OrderBy(session => session.StartsAtUtc)
            .Take(6)
            .ToList();

        var trainerName =
            $"{trainer.FirstName} {trainer.LastName}".Trim();

        var model = new TrainerDashboardViewModel
        {
            TrainerName = trainerName,
            Specialty = trainer.Specialty,
            PendingRequestCount =
                pendingRequestCount,
            UpcomingPersonalTrainingCount =
                upcomingPersonalTrainingCount,
            ActiveGroupClassCount =
                activeGroupClassCount,
            UpcomingClassSessionCount =
                upcomingClassSessionCount,
            CompletedLessonCountThisMonth = completedPersonalThisMonth + completedGroupThisMonth,
            CompletedLessonCountThisWeek = completedPersonalThisWeek + completedGroupThisWeek,
            CompletedPersonalThisMonth = completedPersonalThisMonth,
            CompletedGroupThisMonth = completedGroupThisMonth,
            CompletedPersonalThisWeek = completedPersonalThisWeek,
            CompletedGroupThisWeek = completedGroupThisWeek,
            RecentPersonalTrainingRequests =
                recentRequests,
            UpcomingClassSessions =
                upcomingSessions
        };

        return View(model);
    }
}
