using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Metia.Discord;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Release;

namespace Metia.Notifications;

// A physical file is a subject in its own right. Its video and local ID are
// links to the content lifecycle, never substitutes for the file key.
internal sealed record NotificationIdentity(string Subject, string? Video = null,
    string? LocalVideo = null, string? PreviousFile = null)
{
    internal static NotificationIdentity? Resolve(object? shokoEvent) => shokoEvent switch
    {
        IVideo video => Content(video),
        VideoFileDetectedEventArgs file => Physical(file.ManagedFolder, file.RelativePath, file.Path),
        VideoFileEventArgs file => Physical(file.ManagedFolder, file.RelativePath, file.Path, file.Video,
            file is VideoFileRelocatedEventArgs moved
                ? FileKey(moved.PreviousManagedFolder, moved.PreviousRelativePath, null) : null),
        VideoReleaseSearchCompletedEventArgs search => Content(search.Video),
        VideoReleaseSavedEventArgs saved => Content(saved.Video),
        VideoReleaseDeletedEventArgs deleted => Content(deleted.Video, deleted.ReleaseInfo),
        SeriesInfoUpdatedEventArgs { SeriesInfo: IShokoSeries { LocalID: > 0 } series } =>
            new(FormattableString.Invariant($"series:{series.LocalID}")),
        _ => null,
    };

    private static NotificationIdentity? Content(IVideo? video, IReleaseInfo? removed = null)
    {
        var local = video is { LocalID: > 0 } ? FormattableString.Invariant($"video:{video.LocalID}") : null;
        var hash = video?.ED2K;
        var size = video?.Size ?? 0;
        if ((string.IsNullOrWhiteSpace(hash) || size <= 0) && removed?.FileSize is > 0)
        {
            hash = removed.Hashes?.FirstOrDefault(h => string.Equals(h.Type, "ED2K", StringComparison.OrdinalIgnoreCase))?.Value;
            size = removed.FileSize.Value;
        }

        var key = !string.IsNullOrWhiteSpace(hash) && size > 0
            ? FormattableString.Invariant($"ed2k:{hash.Trim().ToUpperInvariant()}:{size}")
            : local;
        return key is null ? null : new(key, key, local);
    }

    private static NotificationIdentity? Physical(IManagedFolder? folder, string? relative, string? absolute,
        IVideo? video = null, string? previous = null)
    {
        if (FileKey(folder, relative, absolute) is not { } key)
            return null;

        var content = Content(video);
        return new(key, content?.Video, content?.LocalVideo, previous);
    }

    private static string? FileKey(IManagedFolder? folder, string? relative, string? absolute)
    {
        string path;
        if (folder is { ID: > 0 } && !string.IsNullOrWhiteSpace(relative))
        {
            var parts = relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Where(part => part != ".").ToArray();
            if (parts.Length == 0 || parts.Contains(".."))
                return null;
            path = FormattableString.Invariant($"{folder.ID}:{string.Join('/', parts)}");
        }
        else if (!string.IsNullOrWhiteSpace(absolute) && Path.IsPathFullyQualified(absolute))
            path = absolute;
        else
            return null;

        return "file:" + Digest(OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path);
    }

    // Empty means that a mapping comparison would be unsafe. Keep each range
    // attached to its own targets when canonicalizing multi-episode releases.
    internal static string MappingFingerprint(IReleaseInfo release)
    {
        if (release.CrossReferences is not { Count: > 0 } links)
            return string.Empty;

        var parts = new List<string>(links.Count);
        foreach (var link in links)
        {
            if (link?.IDs is not { Count: > 0 } ids)
                return string.Empty;
            var targets = ids.Where(id => id.EntityType == MetadataEntityType.Episode || id.EntityType == MetadataEntityType.Movie)
                .Select(id => id.ToString()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (targets.Length == 0)
                return string.Empty;
            parts.Add(JsonSerializer.Serialize(new { link.PercentageStart, link.PercentageEnd, targets }));
        }
        return Digest(string.Join('\n', parts.Order(StringComparer.Ordinal)));
    }

    // Discord credentials rotate independently of the webhook's destination.
    internal DeliveryKey? ForDelivery(string webhookUrl, string kind, long generation)
    {
        if (!DiscordWebhookClient.IsValidWebhookUrl(webhookUrl))
            return null;
        var uri = new Uri(webhookUrl);
        var segments = uri.AbsolutePath.Split('/');
        if (segments.Length < 5 || segments[4].Length == 0 ||
            !ulong.TryParse(segments[3], out var destination) || destination == 0)
            return null;

        ulong? thread = null;
        if (QueryHelpers.ParseQuery(uri.Query).TryGetValue("thread_id", out var value))
        {
            if (!ulong.TryParse(value, out var id) || id == 0)
                return null;
            thread = id;
        }
        return new(destination, thread, kind, Subject, generation);
    }

    private static string Digest(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

internal sealed record DeliveryKey(ulong Destination, ulong? Thread, string Kind, string Subject, long Generation);
