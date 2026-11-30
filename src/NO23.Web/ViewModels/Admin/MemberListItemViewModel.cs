namespace NO23.Web.ViewModels.Admin;

public class MemberListItemViewModel
{
    public NO23.Web.ViewModels.Member.LessonCreditSummary? Credits { get; set; }
    public MemberPaymentSummary Payments { get; set; } = new();
    public string Id { get; init; } = string.Empty;

    public string FullName { get; init; } = string.Empty;

    public string Email { get; init; } = string.Empty;

    public string? PhoneNumber { get; init; }

    public string? GuardianName { get; init; }

    public string? GuardianPhone { get; init; }

    public string PackageName { get; init; } = string.Empty;

    public DateTime? MembershipEndsAtUtc { get; init; }

    public string? FamilyCode { get; init; }

    public int SiblingDiscountPercent { get; init; }

    public string? FitnessGoal { get; init; }

    public int RemainingClassCredits { get; init; }

    public bool IsUnlimitedPackage { get; init; }
    public bool IsKitchenOnly { get; init; }

    public int MemberProfileId { get; init; }

    public int? AssignedTrainerId { get; init; }

    public string? AssignedTrainerName { get; init; }

    public DateTime CreatedAtUtc { get; init; }
}
