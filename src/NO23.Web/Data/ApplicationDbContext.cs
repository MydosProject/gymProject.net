using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using NO23.Web.Domain.Entities;

namespace NO23.Web.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
    : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<MemberLessonAccount> MemberLessonAccounts => Set<MemberLessonAccount>();
    public DbSet<LessonCreditMovement> LessonCreditMovements => Set<LessonCreditMovement>();
    public DbSet<LessonConversionRule> LessonConversionRules => Set<LessonConversionRule>();
    public DbSet<MemberProgressPhoto> MemberProgressPhotos => Set<MemberProgressPhoto>();
    public DbSet<AppointmentRequest> AppointmentRequests => Set<AppointmentRequest>();
    public DbSet<AppointmentScheduleHistory> AppointmentScheduleHistories => Set<AppointmentScheduleHistory>();

    public DbSet<UserNotification> UserNotifications => Set<UserNotification>();

    public DbSet<MembershipPackage> MembershipPackages => Set<MembershipPackage>();

    public DbSet<MembershipPackageOption> MembershipPackageOptions => Set<MembershipPackageOption>();

    public DbSet<ServicePackage> ServicePackages => Set<ServicePackage>();

    public DbSet<ServicePackageFeature> ServicePackageFeatures => Set<ServicePackageFeature>();

    public DbSet<ServicePackageVariant> ServicePackageVariants => Set<ServicePackageVariant>();

    public DbSet<ServicePackageApplication> ServicePackageApplications =>
        Set<ServicePackageApplication>();

    public DbSet<MemberProfile> MemberProfiles => Set<MemberProfile>();

    public DbSet<Trainer> Trainers => Set<Trainer>();

    public DbSet<GroupClass> GroupClasses => Set<GroupClass>();

    public DbSet<ClassSession> ClassSessions => Set<ClassSession>();

    public DbSet<ClassReservation> ClassReservations => Set<ClassReservation>();

    public DbSet<PersonalTrainingRequest> PersonalTrainingRequests =>
        Set<PersonalTrainingRequest>();

    public DbSet<PersonalTrainingSession> PersonalTrainingSessions =>
        Set<PersonalTrainingSession>();

    public DbSet<PersonalTrainingSessionHistory> PersonalTrainingSessionHistories =>
        Set<PersonalTrainingSessionHistory>();

    public DbSet<TrainerConversation> TrainerConversations =>
        Set<TrainerConversation>();

    public DbSet<TrainerMessage> TrainerMessages =>
        Set<TrainerMessage>();

    public DbSet<KitchenMenuItem> KitchenMenuItems => Set<KitchenMenuItem>();

    public DbSet<KitchenAllergen> KitchenAllergens => Set<KitchenAllergen>();

    public DbSet<KitchenMenuItemAllergen> KitchenMenuItemAllergens => Set<KitchenMenuItemAllergen>();

    public DbSet<MemberAllergen> MemberAllergens => Set<MemberAllergen>();

    public DbSet<KitchenSubscription> KitchenSubscriptions => Set<KitchenSubscription>();

    public DbSet<KitchenSubscriptionPackage> KitchenSubscriptionPackages =>
        Set<KitchenSubscriptionPackage>();

    public DbSet<KitchenMealPlan> KitchenMealPlans => Set<KitchenMealPlan>();

    public DbSet<KitchenMealPlanDay> KitchenMealPlanDays => Set<KitchenMealPlanDay>();

    public DbSet<KitchenMealPlanItem> KitchenMealPlanItems => Set<KitchenMealPlanItem>();

    public DbSet<KitchenIngredient> KitchenIngredients => Set<KitchenIngredient>();

    public DbSet<KitchenRecipeIngredient> KitchenRecipeIngredients =>
        Set<KitchenRecipeIngredient>();

    public DbSet<KitchenProductionPlan> KitchenProductionPlans =>
        Set<KitchenProductionPlan>();

    public DbSet<KitchenProductionPlanItem> KitchenProductionPlanItems =>
        Set<KitchenProductionPlanItem>();

    public DbSet<KitchenProductionPlanMaterial> KitchenProductionPlanMaterials =>
        Set<KitchenProductionPlanMaterial>();

    public DbSet<KitchenStockMovement> KitchenStockMovements => Set<KitchenStockMovement>();

    public DbSet<ShopProduct> ShopProducts => Set<ShopProduct>();

    public DbSet<UploadedImage> UploadedImages => Set<UploadedImage>();

    public DbSet<ShopProductVariant> ShopProductVariants =>
        Set<ShopProductVariant>();

    public DbSet<ShoppingCart> ShoppingCarts => Set<ShoppingCart>();

    public DbSet<CartItem> CartItems => Set<CartItem>();

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<OrderItem> OrderItems => Set<OrderItem>();

    public DbSet<DiscountCampaign> DiscountCampaigns => Set<DiscountCampaign>();

    public DbSet<PaymentTransaction> PaymentTransactions => Set<PaymentTransaction>();

    public DbSet<OrderPaymentInstallment> OrderPaymentInstallments => Set<OrderPaymentInstallment>();

    public DbSet<Expense> Expenses => Set<Expense>();

    public DbSet<CommunityEvent> CommunityEvents => Set<CommunityEvent>();

    public DbSet<CommunityEventReservation> CommunityEventReservations =>
        Set<CommunityEventReservation>();

    public DbSet<CommunityChallenge> CommunityChallenges => Set<CommunityChallenge>();

    public DbSet<CommunityChallengeParticipation> CommunityChallengeParticipations =>
        Set<CommunityChallengeParticipation>();

    public DbSet<ChallengeProgressEntry> ChallengeProgressEntries => Set<ChallengeProgressEntry>();

    public DbSet<MemberProgressEntry> MemberProgressEntries => Set<MemberProgressEntry>();

    public DbSet<BlogPost> BlogPosts => Set<BlogPost>();

    public DbSet<SuccessStory> SuccessStories => Set<SuccessStory>();

    // Keeps one-to-one requests in step with their calendar lessons (see PersonalTrainingRequestLink).
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        NO23.Web.Services.PersonalTrainingRequestLink.Sync(this);
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        await NO23.Web.Services.PersonalTrainingRequestLink.SyncAsync(this, cancellationToken);
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.ApplyConfigurationsFromAssembly(typeof(ApplicationDbContext).Assembly);
    }
}
