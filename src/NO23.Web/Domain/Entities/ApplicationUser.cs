using Microsoft.AspNetCore.Identity;

namespace NO23.Web.Domain.Entities;

public class ApplicationUser : IdentityUser
{
    public string? FirstName { get; set; }

    public string? LastName { get; set; }

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? LastLoginAtUtc { get; set; }

    // Set when an admin gives a temporary password; the user must pick their own at next login.
    public bool MustChangePassword { get; set; }

    public MemberProfile? MemberProfile { get; set; }

    public Trainer? TrainerProfile { get; set; }

    public ICollection<UserNotification> Notifications { get; set; } = new List<UserNotification>();

    public ICollection<TrainerMessage> SentTrainerMessages { get; set; } = [];
}
