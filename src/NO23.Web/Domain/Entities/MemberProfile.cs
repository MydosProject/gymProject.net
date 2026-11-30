namespace NO23.Web.Domain.Entities;

public class MemberProfile
{
    public int Id { get; set; }

    public string ApplicationUserId { get; set; } = string.Empty;

    public ApplicationUser ApplicationUser { get; set; } = null!;

    public string? NationalIdentityNumber { get; set; }

    public DateOnly? BirthDate { get; set; }

    // Parent or guardian contact; required for members under 18.
    public string? GuardianName { get; set; }

    public string? GuardianPhone { get; set; }

    public int MembershipPackageId { get; set; }

    public MembershipPackage MembershipPackage { get; set; } = null!;

    public int? MembershipPackageOptionId { get; set; }

    public MembershipPackageOption? MembershipPackageOption { get; set; }

    public int? ServicePackageVariantId { get; set; }

    public ServicePackageVariant? ServicePackageVariant { get; set; }

    public string? FamilyCode { get; set; }

    public int SiblingDiscountPercent { get; set; }

    public string? FitnessGoal { get; set; }

    public int RemainingClassCredits { get; set; }
    public Guid? LessonPeriodId { get; set; }
    public bool MembershipActivationPending { get; set; }
    public ICollection<MemberLessonAccount> LessonAccounts { get; set; } = [];

    public DateTime? MembershipStartsAtUtc { get; set; }

    public DateTime? MembershipEndsAtUtc { get; set; }

    public int? LastMembershipOrderId { get; set; }

    public int? AssignedTrainerId { get; set; }

    public Trainer? AssignedTrainer { get; set; }

    /// <summary>Üyenin paylaşabileceği, kayıt sırasında kullanılabilen benzersiz davet kodu.</summary>
    public string ReferralCode { get; set; } = string.Empty;

    /// <summary>Bu üyeyi davet eden üyenin profil anahtarı.</summary>
    public int? ReferredByMemberProfileId { get; set; }

    public MemberProfile? ReferredByMemberProfile { get; set; }

    public ICollection<MemberProfile> ReferredMembers { get; set; } = [];

    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAtUtc { get; set; }

    public ICollection<ClassReservation> ClassReservations { get; set; } = [];

    public ICollection<PersonalTrainingRequest> PersonalTrainingRequests { get; set; } = [];

    public ICollection<PersonalTrainingSession> PersonalTrainingSessions { get; set; } = [];

    public ICollection<TrainerConversation> TrainerConversations { get; set; } = [];

    public ICollection<CommunityChallengeParticipation> CommunityChallengeParticipations { get; set; } = [];

    public ICollection<CommunityEventReservation> CommunityEventReservations { get; set; } = [];

    public ICollection<MemberProgressEntry> ProgressEntries { get; set; } = [];

    public ICollection<KitchenSubscription> KitchenSubscriptions { get; set; } = [];

    public ICollection<MemberAllergen> Allergens { get; set; } = [];

    public ShoppingCart? ShoppingCart { get; set; }

    public ICollection<Order> Orders { get; set; } = [];
}
