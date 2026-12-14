using Metia.Configuration;
using Metia.History;

namespace Metia.Notifications;

internal static class NotificationPolicy
{
    internal static bool AllowsMatch(VideoState? previous, NotificationOptions options, DateTime? importedAt, DateTimeOffset now)
    {
        if (previous?.State is Lifecycle.Removed or Lifecycle.Reimported or Lifecycle.ReimportUnmatched && !options.NotifyReimports)
            return false;

        return options.MatchPolicy switch
        {
            MatchPolicy.LegacyAgeFilter => importedAt is null || importedAt >= now.UtcDateTime.AddMinutes(-options.LegacyWindowMinutes),
            MatchPolicy.NewImportsOnly => previous is null || previous.State is Lifecycle.Hashed or Lifecycle.Removed or Lifecycle.Reimported,
            MatchPolicy.AllChanges => true,
            _ => previous?.State != Lifecycle.Matched || options.MappingCorrections,
        };
    }

    internal static TimeSpan? RepeatInterval(string subject, string kind, NotificationOptions options) =>
        subject.StartsWith("file:", StringComparison.Ordinal)
            ? TimeSpan.FromMinutes(options.FileCooldownMinutes)
            : kind == "MappingFailed" && options.UnresolvedReminderHours > 0
                ? TimeSpan.FromHours(options.UnresolvedReminderHours)
                : null;
}
