using NO23.Web.Services;

namespace NO23.Web.Extensions;

// Stored times are UTC. Show them in club time (Istanbul) whatever time zone the server runs in;
// DateTime.ToLocalTime() would use the server's own zone instead.
public static class ClubTimeExtensions
{
    public static DateTime ToClubTime(this DateTime utc) => ClubTime.ToLocal(utc);
}
