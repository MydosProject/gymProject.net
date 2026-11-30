using Microsoft.EntityFrameworkCore;
using NO23.Web.Data;

namespace NO23.Web.Services;

// A duet lesson: two members on the DÜET PERSONAL TRAINING package train with one
// trainer at the same time. Each member keeps their own lesson and their own credits;
// the trainer may then hold two one-to-one lessons in the same slot.
public static class DuetLessons
{
    public const string PackageSlug = "duet-pt";
    public const int MaxMembers = 2;

    public readonly record struct Lesson(int MemberId, DateTime Start, int Duration, bool IsDuet);

    public static async Task<HashSet<int>> MemberIdsAsync(ApplicationDbContext db, IEnumerable<int> memberIds)
    {
        var ids = memberIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        return (await db.MemberProfiles.AsNoTracking()
            .Where(member => ids.Contains(member.Id) && member.ServicePackageVariant != null &&
                member.ServicePackageVariant.ServicePackage.Slug == PackageSlug)
            .Select(member => member.Id)
            .ToListAsync()).ToHashSet();
    }

    // The trainer's other lessons that overlap this one may stay only when they form a duet:
    // every member on the DÜET package, same start and length, two members at most.
    public static bool CanShareTrainer(Lesson lesson, IReadOnlyCollection<Lesson> overlapping) =>
        overlapping.Count == 0 ||
        (lesson.IsDuet && overlapping.Count < MaxMembers &&
            overlapping.All(other => other.IsDuet && other.MemberId != lesson.MemberId &&
                other.Start == lesson.Start && other.Duration == lesson.Duration));

    public static string TrainerBusyMessage(bool memberIsDuet) => memberIsDuet
        ? "Antrenörün bu saatte başka bir birebir dersi var. Düet dersi için diğer üyenin de DÜET paketinde olması ve dersin aynı saatte, aynı sürede olması gerekir (en fazla 2 kişi)."
        : "Antrenörün bu saatte başka bir birebir dersi var. Aynı saatte iki üyeye ders ancak ikisi de DÜET paketindeyse verilebilir.";
}
