namespace NO23.Web.Services;

// Conflict messages that say what is already in the calendar and when,
// so the admin or trainer knows which lesson to move instead of guessing.
public static class CalendarConflictText
{
    public static string Span(DateTime startUtc, int minutes) =>
        $"{ClubTime.ToLocal(startUtc):dd.MM.yyyy HH:mm}–{ClubTime.ToLocal(startUtc.AddMinutes(minutes)):HH:mm}";

    public static string MemberLesson(DateTime startUtc, int minutes, string? trainerName) =>
        $"Üyenin {Span(startUtc, minutes)} arasında {With(trainerName)}birebir dersi var.";

    public static string TrainerLesson(DateTime startUtc, int minutes, string? memberName) =>
        $"Antrenörün {Span(startUtc, minutes)} arasında {With(memberName)}birebir dersi var.";

    public static string TrainerGroupClass(DateTime startUtc, int minutes, string? className) =>
        $"Antrenörün {Span(startUtc, minutes)} arasında {Named(className)}grup dersi var.";

    public static string MemberGroupClass(DateTime startUtc, int minutes, string? className) =>
        $"Katılımcının {Span(startUtc, minutes)} arasında {Named(className)}grup dersi rezervasyonu var.";

    public static string MemberGroupBooking(DateTime startUtc, int minutes, string? className) =>
        $"Üyenin {Span(startUtc, minutes)} arasında {Named(className)}grup dersi rezervasyonu var.";

    public static string Appointment(DateTime startUtc, int minutes) =>
        $"Antrenörün {Span(startUtc, minutes)} arasında ön görüşmesi var.";

    private static string With(string? name) => string.IsNullOrWhiteSpace(name) ? string.Empty : $"{name.Trim()} ile ";
    private static string Named(string? name) => string.IsNullOrWhiteSpace(name) ? string.Empty : $"\"{name.Trim()}\" ";
}
