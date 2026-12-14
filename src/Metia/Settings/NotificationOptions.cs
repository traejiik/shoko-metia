using System.Text.Json.Serialization;

namespace Metia.Configuration;

/// <summary>Match changes that may produce notifications.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MatchPolicy>))]
public enum MatchPolicy
{
    /// <summary>Allow new imports and matches that resolve a known failure.</summary>
    NewImportsAndResolved,
    /// <summary>Allow first matches of new imports.</summary>
    NewImportsOnly,
    /// <summary>Include corrections to existing mappings.</summary>
    AllChanges,
    /// <summary>Require a recent import timestamp when one is available.</summary>
    LegacyAgeFilter,
}

/// <summary>Notification lifecycle and delivery history settings.</summary>
public sealed class NotificationOptions
{
    /// <summary>Which matches can produce a notification.</summary>
    public MatchPolicy MatchPolicy { get; set; }
    /// <summary>Maximum import age in legacy mode.</summary>
    public int LegacyWindowMinutes { get; set; } = 10;
    /// <summary>Allow corrections in the default match mode.</summary>
    public bool MappingCorrections { get; set; }
    /// <summary>Suppress first observations of pre-existing videos.</summary>
    public bool ProtectExistingLibrary { get; set; } = true;
    /// <summary>Announce a video matched again after final removal.</summary>
    public bool NotifyReimports { get; set; } = true;
    /// <summary>Suppress repeat deliveries of the same transition.</summary>
    public bool PreventDuplicates { get; set; } = true;
    /// <summary>Minutes between successful sends for each file and event type.</summary>
    public int FileCooldownMinutes { get; set; } = 10;
    /// <summary>Hours between reminders on a subsequent failed search. Zero disables reminders.</summary>
    public int UnresolvedReminderHours { get; set; }
    /// <summary>Keep delivery and observation history on disk between restarts.</summary>
    [Shoko.Abstractions.Config.Attributes.RequiresRestart]
    public bool RememberHistory { get; set; } = true;

    internal IReadOnlyDictionary<string, IReadOnlyList<string>> Validate()
    {
        var errors = new Dictionary<string, IReadOnlyList<string>>();
        if (!Enum.IsDefined(MatchPolicy))
            errors[nameof(MatchPolicy)] = ["Choose a supported match policy."];
        if (LegacyWindowMinutes is < 1 or > 1440)
            errors[nameof(LegacyWindowMinutes)] = ["Enter 1 to 1440 minutes."];
        if (FileCooldownMinutes is < 1 or > 1440)
            errors[nameof(FileCooldownMinutes)] = ["Enter 1 to 1440 minutes."];
        if (UnresolvedReminderHours is not (0 or 6 or 12 or 24 or 168))
            errors[nameof(UnresolvedReminderHours)] = ["Choose a supported reminder interval."];
        return errors;
    }
}
