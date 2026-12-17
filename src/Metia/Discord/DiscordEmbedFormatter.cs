using System.Globalization;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Services;
using Metia.Templates;

namespace Metia.Discord;

/// <summary>
/// Pure static mapper converting Shoko Server events into Discord Webhook Rich Embed payloads.
/// </summary>
public static class DiscordEmbedFormatter
{
    private const string DefaultInstanceName = "Metia";
    internal const string DefaultAuthorIconUrl = "attachment://metia-symbol.png";

    /// <summary>
    /// Batch key for <c>VideoFileDeleted</c> events where another copy of the video remains in the library.
    /// </summary>
    internal const string DuplicateFileRemovedEventName = "DuplicateFileRemoved";

    private const int ColorGreen = 0x57F287;
    private const int ColorRed = 0xED4245;
    private const int ColorBlue = 0x5865F2;
    private const int ColorYellow = 0xFEE75C;
    private const int ColorOrange = 0xE67E22;

    private static readonly DiscordEmbedFooter DefaultFooter = new() { Text = DefaultInstanceName };

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoReleaseService.ReleaseSaved"/> event
    /// using the declarative <see cref="NotificationTemplateSet"/> and resolved <paramref name="tokens"/>.
    /// </summary>
    /// <param name="e">Release saved event arguments.</param>
    /// <param name="templates">Active notification template set.</param>
    /// <param name="tokens">Resolved token dictionary.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>Metia</c>).</param>
    /// <param name="imageManager">Optional Shoko image manager used to resolve public remote artwork URLs.</param>
    /// <returns>Notification envelope containing the rendered payload and optional artwork descriptors.</returns>
    public static NotificationEnvelope FormatReleaseSaved(
        VideoReleaseSavedEventArgs e,
        NotificationTemplateSet templates,
        IReadOnlyDictionary<string, string?> tokens,
        string? instanceName = null,
        IImageManager? imageManager = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(tokens);

        var series = e.Video?.Series?.FirstOrDefault();
        var isMovie = series?.Type == AnimeType.Movie;
        var template = isMovie ? templates.MovieMatched : templates.EpisodeMatched;
        ArgumentNullException.ThrowIfNull(template);

        var posterImage = template.ShowPoster ? series?.PrimaryImage : null;
        IImage? backdropImage = null;
        if (template.ShowBackdrop)
        {
            var episodes = e.Video?.Episodes;
            var singleEpisode = !isMovie && episodes is { Count: 1 } ? episodes[0] : null;
            backdropImage = CanResolveImage(singleEpisode?.BackdropImage, imageManager)
                ? singleEpisode!.BackdropImage
                : series?.BackdropImage;
        }

        return RenderTemplatedEnvelope(template, tokens, instanceName, ColorGreen, posterImage, backdropImage, imageManager);
    }

    /// <summary>
    /// Formats a failed <see cref="Shoko.Abstractions.Video.Services.IVideoReleaseService.SearchCompleted"/> event
    /// using the <see cref="NotificationTemplateSet.ManualInteractionNeeded"/> template.
    /// </summary>
    /// <param name="e">Release search completed event arguments.</param>
    /// <param name="templates">Active notification template set.</param>
    /// <param name="tokens">Resolved token dictionary.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>Metia</c>).</param>
    /// <returns>Notification envelope with no artwork attachments.</returns>
    public static NotificationEnvelope FormatMappingFailed(
        VideoReleaseSearchCompletedEventArgs e,
        NotificationTemplateSet templates,
        IReadOnlyDictionary<string, string?> tokens,
        string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(templates.ManualInteractionNeeded);

        return RenderTemplatedEnvelope(templates.ManualInteractionNeeded, tokens, instanceName, ColorOrange);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoService.VideoFileDetected"/> event.
    /// </summary>
    /// <param name="e">Video file detected event arguments.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>Metia</c>).</param>
    /// <returns>Notification envelope with empty attachments.</returns>
    public static NotificationEnvelope FormatVideoFileDetected(VideoFileDetectedEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        var fileName = TokenMapBuilder.FirstNonEmpty(Path.GetFileName(e.RelativePath), e.RelativePath);
        AddFieldIfNotEmpty(fields, "File", fileName);
        AddPathFieldIfDistinct(fields, e.RelativePath, fileName);
        AddFieldIfNotEmpty(fields, "Folder", e.ManagedFolder?.Name, inline: true);

        return BuildEnvelope("Video File Detected", ColorBlue, instanceName, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoService.VideoFileHashed"/> event.
    /// </summary>
    /// <param name="e">Video file hashed event arguments.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>Metia</c>).</param>
    /// <returns>Notification envelope with empty attachments.</returns>
    public static NotificationEnvelope FormatVideoFileHashed(VideoFileHashedEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        AddFieldIfNotEmpty(fields, "File", ResolveFileName(e.File, e.Video, e.RelativePath));

        var size = TokenMapBuilder.ResolveFileSize(e.File, e.Video);
        if (size > 0)
            AddFieldIfNotEmpty(fields, "Size", TokenMapBuilder.FormatFileSize(size), inline: true);

        AddFieldIfNotEmpty(fields, "ED2K", e.Video?.ED2K, inline: true);

        return BuildEnvelope("Video File Hashed", ColorBlue, instanceName, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoService.VideoFileRelocated"/> event.
    /// </summary>
    /// <param name="e">Video file relocated event arguments.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>Metia</c>).</param>
    /// <returns>Notification envelope with empty attachments.</returns>
    public static NotificationEnvelope FormatVideoFileRelocated(VideoFileRelocatedEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        AddFieldIfNotEmpty(fields, "From", e.PreviousRelativePath);
        AddFieldIfNotEmpty(fields, "To", e.RelativePath);

        return BuildEnvelope("Video File Relocated", ColorYellow, instanceName, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoService.VideoFileDeleted"/> event.
    /// </summary>
    /// <param name="e">Video file deleted event arguments.</param>
    /// <param name="keptCopy">Another file of the same video that survives the delete (see <see cref="FindKeptCopy"/>), or <c>null</c> when the deleted file was the last copy.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>Metia</c>).</param>
    /// <returns>A red delete card, or a blue duplicate-removed card when <paramref name="keptCopy"/> is set; attachments are empty.</returns>
    public static NotificationEnvelope FormatVideoFileDeleted(VideoFileEventArgs e, IVideoFile? keptCopy, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        var fileName = ResolveFileName(e.File, e.Video, e.RelativePath);
        AddFieldIfNotEmpty(fields, "File", fileName);

        if (keptCopy is null)
        {
            AddPathFieldIfDistinct(fields, e.RelativePath, fileName);
            return BuildEnvelope("Video File Deleted", ColorRed, instanceName, fields: fields);
        }

        AddFieldIfNotEmpty(fields, "Kept", TokenMapBuilder.FirstNonEmpty(keptCopy.RelativePath, keptCopy.FileName));
        var size = TokenMapBuilder.ResolveFileSize(e.File, e.Video);
        if (size > 0)
            AddFieldIfNotEmpty(fields, "Size", TokenMapBuilder.FormatFileSize(size), inline: true);

        return BuildEnvelope("Duplicate File Removed", ColorBlue, instanceName, fields: fields);
    }

    /// <summary>
    /// Finds another file of the same video that survives a delete (Shoko raises <c>VideoFileDeleted</c> before removing the record).
    /// </summary>
    /// <param name="e">Video file event arguments.</param>
    /// <returns>The first other file of the video, or <c>null</c> when the deleted file was the last copy.</returns>
    internal static IVideoFile? FindKeptCopy(VideoFileEventArgs e) =>
        e.File is not null
            ? e.Video?.Files?.FirstOrDefault(file => file is not null && file.ID != e.File.ID)
            : null;

    /// <summary>
    /// Formats a debounced batch of video file events of one type, failed release matches
    /// (<c>SearchCompleted</c>), or release deletions (<c>ReleaseDeleted</c>), as a compact summary card.
    /// </summary>
    /// <param name="eventName">Batch event name (for example <c>VideoFileHashed</c>, <c>SearchCompleted</c> or <c>ReleaseDeleted</c>).</param>
    /// <param name="items">Batched file snapshots; the <c>Files</c> field lists their names alphabetically.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>Metia</c>).</param>
    /// <returns>Notification envelope with empty attachments.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="eventName"/> is not a supported batched event name.</exception>
    public static NotificationEnvelope FormatVideoFilesBatched(
        string eventName,
        IReadOnlyList<FileEventBatchItem> items,
        string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(eventName);
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            throw new ArgumentException("At least one batched file is required.", nameof(items));

        var (title, color) = eventName switch
        {
            nameof(IVideoService.VideoFileDetected) => ("Video Files Detected", ColorBlue),
            nameof(IVideoService.VideoFileHashed) => ("Video Files Hashed", ColorBlue),
            nameof(IVideoService.VideoFileRelocated) => ("Video Files Relocated", ColorYellow),
            nameof(IVideoService.VideoFileDeleted) => ("Video Files Deleted", ColorRed),
            DuplicateFileRemovedEventName => ("Duplicate Files Removed", ColorBlue),
            nameof(IVideoReleaseService.SearchCompleted) => ("Manual Interaction Needed", ColorOrange),
            nameof(IVideoReleaseService.ReleaseDeleted) => ("Releases Deleted", ColorOrange),
            _ => throw new ArgumentOutOfRangeException(nameof(eventName), eventName, "Unsupported batched event name."),
        };

        var fields = new List<DiscordEmbedField>();
        var fileLines = items
            .Where(item => !string.IsNullOrWhiteSpace(item.FileName))
            .Select(item => item.FileName!.Trim())
            .Order(StringComparer.InvariantCultureIgnoreCase)
            .Select(name => $"• {name.ReplaceLineEndings(" ")}")
            .ToList();
        AddFieldIfNotEmpty(fields, "Files", JoinFileLinesWithinFieldLimit(fileLines));

        var totalSize = items.Where(item => item.FileSizeBytes > 0).Sum(item => item.FileSizeBytes);
        if (totalSize > 0)
            AddFieldIfNotEmpty(fields, "Total Size", TokenMapBuilder.FormatFileSize(totalSize), inline: true);

        if (eventName == DuplicateFileRemovedEventName)
        {
            var keptSuffix = items.Count == 1 ? "original still" : "originals still";
            AddFieldIfNotEmpty(fields, "Kept", $"{items.Count.ToString(CultureInfo.InvariantCulture)} {keptSuffix} in the library");
        }

        return BuildEnvelope(
            $"{title} ({items.Count.ToString(CultureInfo.InvariantCulture)})",
            color,
            instanceName,
            fields: fields);
    }

    private static string JoinFileLinesWithinFieldLimit(IReadOnlyList<string> fileLines)
    {
        var joined = string.Join('\n', fileLines);
        if (joined.Length <= TemplateRenderer.MaxFieldValueLength)
            return joined;

        var builder = new System.Text.StringBuilder();
        var included = 0;
        while (included < fileLines.Count)
        {
            var remainingAfter = fileLines.Count - included - 1;
            var separatorLength = included == 0 ? 0 : 1;
            var projectedLength = builder.Length + separatorLength + fileLines[included].Length
                + 1 + MoreLine(remainingAfter).Length;
            if (projectedLength > TemplateRenderer.MaxFieldValueLength)
                break;

            if (included > 0)
                builder.Append('\n');

            builder.Append(fileLines[included]);
            included++;
        }

        if (included > 0)
            builder.Append('\n');

        return builder.Append(MoreLine(fileLines.Count - included)).ToString();
    }

    private static string MoreLine(int hiddenCount) =>
        $"(+{hiddenCount.ToString(CultureInfo.InvariantCulture)} more)";

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoReleaseService.ReleaseDeleted"/> event.
    /// </summary>
    /// <param name="e">Release deleted event arguments (<see cref="VideoReleaseDeletedEventArgs.Video"/> may be <c>null</c>).</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>Metia</c>).</param>
    /// <returns>Notification envelope with empty attachments.</returns>
    public static NotificationEnvelope FormatReleaseDeleted(VideoReleaseDeletedEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        var primaryFile = TokenMapBuilder.ResolvePrimaryFile(e.Video);
        var fileName = ResolveFileName(primaryFile, e.Video) ?? e.ReleaseInfo?.OriginalFilename;
        AddFieldIfNotEmpty(fields, "File", fileName);
        AddPathFieldIfDistinct(fields, primaryFile?.RelativePath, fileName);
        AddFieldIfNotEmpty(fields, "ED2K", e.Video?.ED2K, inline: true);
        if (e.Video?.Size > 0)
            AddFieldIfNotEmpty(fields, "Size", TokenMapBuilder.FormatFileSize(e.Video.Size), inline: true);

        var group = e.ReleaseInfo?.Group;
        AddFieldIfNotEmpty(fields, "Release Group", TokenMapBuilder.FirstNonEmpty(group?.Name, group?.ShortName), inline: true);
        AddFieldIfNotEmpty(fields, "Provider", e.ReleaseInfo?.ProviderName, inline: true);
        AddFieldIfNotEmpty(fields, "Release URI", e.ReleaseInfo?.ReleaseURI);

        return BuildEnvelope("Release Deleted", ColorOrange, instanceName, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Metadata.Services.IMetadataService.SeriesRemoved"/> event.
    /// </summary>
    /// <param name="e">Series info updated event arguments.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>Metia</c>).</param>
    /// <returns>Notification envelope with empty attachments.</returns>
    public static NotificationEnvelope FormatSeriesRemoved(SeriesInfoUpdatedEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var series = e.SeriesInfo;
        var fields = new List<DiscordEmbedField>();
        var title = series?.Title;
        if (!string.IsNullOrWhiteSpace(title) && series?.AirDate is { } airDate)
            title = $"{title.Trim()} ({airDate.Year.ToString(CultureInfo.InvariantCulture)})";

        AddFieldIfNotEmpty(fields, "Series", title);
        if (series is not null && series.Type != AnimeType.Unknown)
            AddFieldIfNotEmpty(fields, "Type", series.Type.ToString(), inline: true);

        if (series is IShokoSeries { LocalID: > 0 } shokoSeries)
            AddFieldIfNotEmpty(fields, "Shoko Series ID", shokoSeries.LocalID.ToString(CultureInfo.InvariantCulture), inline: true);

        return BuildEnvelope("Series Removed", ColorRed, instanceName, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Metadata.Services.IMetadataService.SeriesAdded"/> event
    /// using the <see cref="NotificationTemplateSet.SeriesAdded"/> template.
    /// </summary>
    /// <param name="e">Series info updated event arguments.</param>
    /// <param name="templates">Active notification template set.</param>
    /// <param name="tokens">Resolved token dictionary.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>Metia</c>).</param>
    /// <param name="imageManager">Optional Shoko image manager used to resolve public remote artwork URLs.</param>
    /// <returns>Notification envelope containing the rendered payload and optional series artwork descriptors.</returns>
    public static NotificationEnvelope FormatSeriesAdded(
        SeriesInfoUpdatedEventArgs e,
        NotificationTemplateSet templates,
        IReadOnlyDictionary<string, string?> tokens,
        string? instanceName = null,
        IImageManager? imageManager = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(templates.SeriesAdded);

        var template = templates.SeriesAdded;
        var posterImage = template.ShowPoster ? e.SeriesInfo?.PrimaryImage : null;
        var backdropImage = template.ShowBackdrop ? e.SeriesInfo?.BackdropImage : null;
        return RenderTemplatedEnvelope(template, tokens, instanceName, ColorGreen, posterImage, backdropImage, imageManager);
    }

    /// <summary>
    /// Formats a debounced batch of matched episodes using the <see cref="NotificationTemplateSet.EpisodesBatched"/> template.
    /// </summary>
    /// <param name="templates">Active notification template set.</param>
    /// <param name="tokens">Resolved batch token dictionary.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>Metia</c>).</param>
    /// <param name="posterImage">Optional series poster artwork.</param>
    /// <param name="backdropImage">Optional series backdrop artwork.</param>
    /// <param name="imageManager">Optional Shoko image manager used to resolve public remote artwork URLs.</param>
    /// <returns>Notification envelope containing the rendered batch payload and optional artwork descriptors.</returns>
    public static NotificationEnvelope FormatEpisodesBatched(
        NotificationTemplateSet templates,
        IReadOnlyDictionary<string, string?> tokens,
        string? instanceName = null,
        IImage? posterImage = null,
        IImage? backdropImage = null,
        IImageManager? imageManager = null)
    {
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(templates.EpisodesBatched);

        var template = templates.EpisodesBatched;
        return RenderTemplatedEnvelope(
            template,
            tokens,
            instanceName,
            ColorGreen,
            template.ShowPoster ? posterImage : null,
            template.ShowBackdrop ? backdropImage : null,
            imageManager);
    }

    /// <summary>
    /// Renders a sample anime notification through the active <see cref="NotificationTemplateSet.EpisodeMatched"/> template.
    /// </summary>
    /// <param name="templates">Active notification template set.</param>
    /// <param name="tokens">Optional sample token dictionary (defaults to <see cref="TokenMapBuilder.CreateSampleTokenMap"/>).</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>Metia</c>).</param>
    /// <returns>Formatted test notification envelope.</returns>
    public static NotificationEnvelope TestNotification(
        NotificationTemplateSet templates,
        IReadOnlyDictionary<string, string?>? tokens = null,
        string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(templates.EpisodeMatched);

        return RenderTemplatedEnvelope(
            templates.EpisodeMatched,
            tokens ?? TokenMapBuilder.CreateSampleTokenMap(),
            instanceName,
            ColorGreen);
    }

    private static NotificationEnvelope RenderTemplatedEnvelope(
        NotificationTemplate template,
        IReadOnlyDictionary<string, string?> tokens,
        string? instanceName,
        int fallbackColor,
        IImage? posterImage = null,
        IImage? backdropImage = null,
        IImageManager? imageManager = null)
    {
        var attachments = new List<EmbedAttachment>(2);

        string? TryAttach(bool enabled, IImage? image, string baseName)
        {
            if (!enabled || image is null)
                return null;

            if (TryResolveRemoteImageUrl(image, imageManager) is { } remoteUrl)
                return remoteUrl;

            if (!IsAvailableImage(image))
                return null;

            var attachment = CreateAttachment(image, baseName);
            attachments.Add(attachment);
            return $"attachment://{attachment.FileName}";
        }

        var context = new DiscordEmbedContext(
            AuthorName: ResolveAuthorName(instanceName),
            AuthorIconUrl: DefaultAuthorIconUrl,
            FooterText: DefaultInstanceName,
            ThumbnailUrl: TryAttach(template.ShowPoster, posterImage, "poster"),
            ImageUrl: TryAttach(template.ShowBackdrop, backdropImage, "backdrop"),
            FallbackColor: fallbackColor,
            Timestamp: DateTimeOffset.UtcNow);

        var embed = TemplateRenderer.Render(template, tokens, context);
        return new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [embed] }, attachments);
    }

    private static bool CanResolveImage(IImage? image, IImageManager? imageManager) =>
        image is not null && (TryResolveRemoteImageUrl(image, imageManager) is not null || IsAvailableImage(image));

    private static string? TryResolveRemoteImageUrl(IImage image, IImageManager? imageManager)
    {
        if (imageManager is null || image.Source is null || image.Source.IsLocal || string.IsNullOrWhiteSpace(image.ResourceID))
            return null;

        var template = imageManager.GetTemplateUrlForSource(image.Source);
        if (string.IsNullOrWhiteSpace(template))
            return null;

        try
        {
            var formatted = string.Format(CultureInfo.InvariantCulture, template, image.ResourceID.Trim());
            if (Uri.TryCreate(formatted, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return uri.AbsoluteUri;
            }
        }
        catch (FormatException)
        {
            return null;
        }

        return null;
    }

    private static bool IsAvailableImage(IImage? image) =>
        image is { IsAvailable: true } && !string.IsNullOrWhiteSpace(image.LocalPath);

    private static EmbedAttachment CreateAttachment(IImage image, string baseName)
    {
        var rawExtension = Path.GetExtension(image.LocalPath).TrimStart('.').ToLowerInvariant();
        var extension = !string.IsNullOrEmpty(rawExtension) && rawExtension.All(char.IsAsciiLetterOrDigit)
            ? rawExtension
            : MapContentTypeToExtension(image.ContentType);

        var rawContentType = image.ContentType?.Trim();
        var contentType = !string.IsNullOrWhiteSpace(rawContentType)
            && !string.Equals(rawContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase)
            ? rawContentType
            : MapExtensionToContentType(extension);

        return new EmbedAttachment($"{baseName}.{extension}", image.LocalPath, contentType);
    }

    private static string MapContentTypeToExtension(string? contentType) =>
        contentType?.Trim().ToLowerInvariant() switch
        {
            "image/png" => "png",
            "image/webp" => "webp",
            "image/gif" => "gif",
            _ => "jpg",
        };

    private static string MapExtensionToContentType(string extension) =>
        extension switch
        {
            "jpg" or "jpeg" => "image/jpeg",
            "png" => "image/png",
            "webp" => "image/webp",
            "gif" => "image/gif",
            _ => "application/octet-stream",
        };

    private static string ResolveAuthorName(string? instanceName) =>
        string.IsNullOrWhiteSpace(instanceName)
            ? DefaultInstanceName
            : TemplateRenderer.Truncate(instanceName.Trim(), TemplateRenderer.MaxAuthorNameLength);

    internal static NotificationEnvelope FormatPluginInstalled(
        string name, Version version, bool updated, string? releaseNotes, string? releaseUrl, string? instanceName = null)
    {
        var escapedName = string.Concat(name.Trim().Select(c => c is '\\' or '*' or '_' or '~' or '`' or '[' or ']'
            ? $"\\{c}" : c.ToString()));
        var boldName = $"**{TemplateRenderer.Truncate(escapedName, TemplateRenderer.MaxFieldValueLength - 4)}**";
        var fields = new List<DiscordEmbedField>(4);
        AddFieldIfNotEmpty(fields, "Plugin", escapedName, inline: true);
        AddFieldIfNotEmpty(fields, "Version", version.ToString(), inline: true);
        AddFieldIfNotEmpty(fields, "Changelog", releaseNotes);
        if (releaseUrl is not null)
            AddFieldIfNotEmpty(fields, "Release", $"[Full release notes]({releaseUrl})");

        var action = updated ? "updated" : "installed";
        var description = $"{boldName} has been {action}.";
        return BuildEnvelope(updated ? "Plugin Updated" : "Plugin Installed", ColorBlue, instanceName, fields, description);
    }

    internal static string? ResolvePluginReleaseUrl(string? repositoryUrl, string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)
            || !Uri.TryCreate(repositoryUrl, UriKind.Absolute, out var repository)
            || repository.Scheme != Uri.UriSchemeHttps || repository.Host != "github.com"
            || !repository.IsDefaultPort || repository.UserInfo.Length != 0)
            return null;

        var path = repository.AbsolutePath.Trim('/').Split('/');
        if (path.Length != 2 || path.Any(segment => segment.Length == 0))
            return null;

        var name = path[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? path[1][..^4] : path[1];
        var url = $"https://github.com/{path[0]}/{name}/releases/tag/{Uri.EscapeDataString(tag.Trim())}";
        return url.Length <= 900 ? url : null;
    }

    internal static NotificationEnvelope FormatRestartRequired(IEnumerable<string> reasons, string? instanceName = null)
    {
        var fields = new List<DiscordEmbedField>(1);
        AddFieldIfNotEmpty(fields, "Reasons", string.Join("\n", reasons.Select(reason => $"- {reason}")));
        return BuildEnvelope("Server Restart Required", ColorYellow, instanceName, fields,
            "Restart Shoko Server to apply pending changes.");
    }

    private static NotificationEnvelope BuildEnvelope(
        string title,
        int color,
        string? instanceName = null,
        IReadOnlyList<DiscordEmbedField>? fields = null,
        string? description = null)
    {
        var payload = new DiscordWebhookPayload
        {
            Embeds =
            [
                new DiscordEmbed
                {
                    Title = title,
                    Description = description,
                    Color = color,
                    Author = new DiscordEmbedAuthor
                    {
                        Name = ResolveAuthorName(instanceName),
                        IconUrl = DefaultAuthorIconUrl,
                    },
                    Fields = fields is { Count: > 0 } ? fields : null,
                    Footer = DefaultFooter,
                    Timestamp = DateTimeOffset.UtcNow,
                },
            ],
        };

        return new NotificationEnvelope(payload);
    }

    private static void AddPathFieldIfDistinct(
        List<DiscordEmbedField> fields,
        string? relativePath,
        string? fileName)
    {
        var trimmedPath = relativePath?.Trim().TrimStart('/', '\\');
        if (!string.IsNullOrWhiteSpace(trimmedPath)
            && !string.Equals(trimmedPath, fileName?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            AddFieldIfNotEmpty(fields, "Path", relativePath);
        }
    }

    private static void AddFieldIfNotEmpty(
        List<DiscordEmbedField> fields,
        string name,
        string? value,
        bool inline = false)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        fields.Add(new DiscordEmbedField
        {
            Name = name,
            Value = TemplateRenderer.Truncate(value.Trim(), TemplateRenderer.MaxFieldValueLength),
            Inline = inline,
        });
    }

    internal static string? ResolveFileName(IVideoFile? file, IVideo? video, string? relativePath = null) =>
        TokenMapBuilder.FirstNonEmpty(
            file?.FileName,
            video?.Files?.FirstOrDefault()?.FileName,
            video?.EarliestKnownName,
            string.IsNullOrWhiteSpace(relativePath) ? null : Path.GetFileName(relativePath));
}
