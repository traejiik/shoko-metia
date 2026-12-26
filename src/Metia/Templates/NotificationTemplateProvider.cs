using System.Text.Json;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Plugin;
using Metia;

namespace Metia.Templates;

/// <summary>
/// Loads, caches, auto-seeds, and resets declarative notification templates in <c>templates.json</c>.
/// </summary>
public sealed class NotificationTemplateProvider
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly object _sync = new();
    private readonly ILogger<NotificationTemplateProvider> _logger;
    private NotificationTemplateSet? _cachedTemplates;
    private DateTime? _cachedLastWriteUtc;
    private bool _seedFailed;

    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationTemplateProvider"/> class using Shoko's application paths.
    /// </summary>
    /// <param name="applicationPaths">Shoko Server application paths.</param>
    /// <param name="logger">Logger instance.</param>
    public NotificationTemplateProvider(IApplicationPaths applicationPaths, ILogger<NotificationTemplateProvider> logger)
        : this(
            Path.Combine(
                (applicationPaths ?? throw new ArgumentNullException(nameof(applicationPaths))).ConfigurationsPath,
                MetiaPlugin.PluginId.ToString(),
                "templates.json"),
            logger)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationTemplateProvider"/> class targeting an explicit file path.
    /// </summary>
    /// <param name="templatesFilePath">Full path to <c>templates.json</c>.</param>
    /// <param name="logger">Logger instance.</param>
    public NotificationTemplateProvider(string templatesFilePath, ILogger<NotificationTemplateProvider> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templatesFilePath);
        ArgumentNullException.ThrowIfNull(logger);

        TemplatesFilePath = templatesFilePath;
        _logger = logger;
    }

    /// <summary>
    /// Full path to the managed <c>templates.json</c> file.
    /// </summary>
    public string TemplatesFilePath { get; }

    /// <summary>
    /// Returns the active <see cref="NotificationTemplateSet"/>, auto-seeding or live-reloading as needed.
    /// </summary>
    public NotificationTemplateSet GetTemplates()
    {
        lock (_sync)
        {
            if (!File.Exists(TemplatesFilePath))
            {
                // A read-only folder would otherwise retry the write and log a warning on every notification.
                if (_seedFailed)
                    return NotificationTemplateSet.CreateDefaults();

                var seeded = WriteDefaultsAndCache(preserveExistingCacheOnFailure: false, out var wrote);
                _seedFailed = !wrote;
                return seeded;
            }

            var lastWriteUtc = File.GetLastWriteTimeUtc(TemplatesFilePath);
            if (_cachedTemplates is not null && _cachedLastWriteUtc == lastWriteUtc)
                return _cachedTemplates;

            try
            {
                using var stream = new FileStream(
                    TemplatesFilePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite);

                var loaded = Normalize(
                    JsonSerializer.Deserialize<NotificationTemplateSet>(stream, SerializerOptions));
                _cachedTemplates = loaded;
                _cachedLastWriteUtc = lastWriteUtc;
                return loaded;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _logger.LogWarning(
                    "Failed to load notification templates. Using fallback templates. Error={Error}",
                    ex.GetType().Name);
                return _cachedTemplates ?? NotificationTemplateSet.CreateDefaults();
            }
        }
    }

    /// <summary>
    /// Attempts to overwrite <c>templates.json</c> with the built-in default template set and refresh the cache.
    /// </summary>
    /// <param name="templates">Resulting active template set (defaults on success, or cached/default fallback on failure).</param>
    /// <returns><c>true</c> if <c>templates.json</c> was written successfully; otherwise <c>false</c>.</returns>
    public bool TryResetToDefaults(out NotificationTemplateSet templates)
    {
        lock (_sync)
        {
            templates = WriteDefaultsAndCache(preserveExistingCacheOnFailure: true, out var wrote);
            return wrote;
        }
    }

    /// <summary>
    /// Normalises an already validated template set (see <see cref="Validate"/>) and atomically persists it to <c>templates.json</c>.
    /// </summary>
    /// <param name="templates">Template set to save; callers must validate it first.</param>
    /// <param name="savedTemplates">Resulting active template set (the saved set on success, or the cached/default fallback on failure).</param>
    /// <returns><c>true</c> if the set was written successfully; otherwise <c>false</c>.</returns>
    public bool TrySaveTemplates(NotificationTemplateSet templates, out NotificationTemplateSet savedTemplates)
    {
        ArgumentNullException.ThrowIfNull(templates);

        lock (_sync)
        {
            var normalised = Normalize(templates);
            if (TryWriteTemplatesAtomically(normalised))
            {
                _seedFailed = false;
                _cachedTemplates = normalised;
                _cachedLastWriteUtc = File.GetLastWriteTimeUtc(TemplatesFilePath);
                savedTemplates = normalised;
                return true;
            }

            savedTemplates = _cachedTemplates ?? NotificationTemplateSet.CreateDefaults();
            return false;
        }
    }

    /// <summary>
    /// Validates a template set without touching disk.
    /// </summary>
    /// <param name="templates">Template set to validate.</param>
    /// <returns>Error messages keyed by field path (for example <c>EpisodeMatched.Fields[0].Name</c>); empty when valid.</returns>
    public static IReadOnlyDictionary<string, string[]> Validate(NotificationTemplateSet templates)
    {
        ArgumentNullException.ThrowIfNull(templates);

        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        (string Name, NotificationTemplate? Card)[] cards =
        [
            (nameof(NotificationTemplateSet.EpisodeMatched), templates.EpisodeMatched),
            (nameof(NotificationTemplateSet.MovieMatched), templates.MovieMatched),
            (nameof(NotificationTemplateSet.EpisodesBatched), templates.EpisodesBatched),
            (nameof(NotificationTemplateSet.SeriesAdded), templates.SeriesAdded),
            (nameof(NotificationTemplateSet.ManualInteractionNeeded), templates.ManualInteractionNeeded),
        ];

        foreach (var (cardName, card) in cards)
        {
            if (card is null)
            {
                errors[cardName] = ["Template card is required."];
                continue;
            }

            if (!string.IsNullOrWhiteSpace(card.Color) && TemplateRenderer.ParseColor(card.Color) is null)
                errors[$"{cardName}.Color"] = ["Colour must be #RRGGBB, #RGB, 0xRRGGBB, a 6-digit hex value, or a number from 0 to 16777215."];

            if (card.Fields is null)
                continue;

            if (card.Fields.Count > TemplateRenderer.MaxFieldCount)
                errors[$"{cardName}.Fields"] = [$"A card may have at most {TemplateRenderer.MaxFieldCount} fields."];

            for (var i = 0; i < card.Fields.Count; i++)
            {
                var field = card.Fields[i];
                if (field is null)
                {
                    errors[$"{cardName}.Fields[{i}]"] = ["Field is required."];
                    continue;
                }

                if (string.IsNullOrWhiteSpace(field.Name))
                    errors[$"{cardName}.Fields[{i}].Name"] = ["Field name must not be blank."];
                if (string.IsNullOrWhiteSpace(field.Value))
                    errors[$"{cardName}.Fields[{i}].Value"] = ["Field value must not be blank."];
            }
        }

        return errors;
    }

    private NotificationTemplateSet WriteDefaultsAndCache(bool preserveExistingCacheOnFailure, out bool wrote)
    {
        var defaults = NotificationTemplateSet.CreateDefaults();
        if (TryWriteTemplatesAtomically(defaults))
        {
            _seedFailed = false;
            _cachedTemplates = defaults;
            _cachedLastWriteUtc = File.Exists(TemplatesFilePath) ? File.GetLastWriteTimeUtc(TemplatesFilePath) : null;
            wrote = true;
            return defaults;
        }

        wrote = false;
        return preserveExistingCacheOnFailure && _cachedTemplates is not null
            ? _cachedTemplates
            : defaults;
    }

    private static NotificationTemplateSet Normalize(NotificationTemplateSet? loaded)
    {
        var defaults = NotificationTemplateSet.CreateDefaults();
        if (loaded is null)
            return defaults;

        loaded.EpisodeMatched ??= defaults.EpisodeMatched;
        loaded.MovieMatched ??= defaults.MovieMatched;
        loaded.EpisodesBatched ??= defaults.EpisodesBatched;
        // Update the previous default title on load. The expanded token remains
        // available for custom titles and fields that reference it.
        if (loaded.EpisodesBatched.Title == "{embed.title}")
            loaded.EpisodesBatched.Title = defaults.EpisodesBatched.Title;
        loaded.SeriesAdded ??= defaults.SeriesAdded;
        loaded.ManualInteractionNeeded ??= defaults.ManualInteractionNeeded;

        // Hand-edited files can hold nulls anywhere, and the settings page rejects them.
        NotificationTemplate[] cards =
            [loaded.EpisodeMatched, loaded.MovieMatched, loaded.EpisodesBatched, loaded.SeriesAdded, loaded.ManualInteractionNeeded];
        foreach (var card in cards)
        {
            card.Fields = card.Fields?.Where(field => field is not null).ToList() ?? [];
            foreach (var field in card.Fields)
            {
                field.Name ??= string.Empty;
                field.Value ??= string.Empty;
            }
        }

        return loaded;
    }

    private bool TryWriteTemplatesAtomically(NotificationTemplateSet templates)
    {
        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(TemplatesFilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            tempPath = Path.Combine(
                directory ?? ".",
                $"{Path.GetFileName(TemplatesFilePath)}.{Guid.NewGuid():N}.tmp");

            var json = JsonSerializer.Serialize(templates, SerializerOptions);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, TemplatesFilePath, overwrite: true);
            tempPath = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Failed to write notification templates error={Error}", ex.GetType().Name);
            return false;
        }
        finally
        {
            if (tempPath is not null && File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogDebug("Failed to delete temporary template file error={Error}", ex.GetType().Name);
                }
            }
        }
    }
}
