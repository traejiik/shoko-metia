using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Plugin;
using Metia.Templates;

namespace Metia.Tests.Templates;

public class NotificationTemplateProviderTests
{
    [Fact]
    public void GetTemplates_WhenMissing_AutoSeedsDefaultsAtPluginConfigurationPath()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var paths = new StubApplicationPaths(tempDir.FullName);
            var logger = new CapturingLogger<NotificationTemplateProvider>();
            var provider = new NotificationTemplateProvider(paths, logger);

            var expectedPath = Path.Combine(
                tempDir.FullName,
                MetiaPlugin.PluginId.ToString(),
                "templates.json");
            Assert.Equal(expectedPath, provider.TemplatesFilePath);
            Assert.False(File.Exists(expectedPath));

            var templates = provider.GetTemplates();

            Assert.True(File.Exists(expectedPath));
            Assert.Equal("{embed.title}", templates.EpisodeMatched.Title);
            Assert.Equal("#57F287", templates.EpisodeMatched.Color);
            Assert.Equal("#57F287", templates.MovieMatched.Color);
            Assert.Equal("#57F287", templates.SeriesAdded.Color);
            Assert.Equal("#E67E22", templates.ManualInteractionNeeded.Color);
            Assert.False(templates.ManualInteractionNeeded.ShowPoster);
            Assert.False(templates.ManualInteractionNeeded.ShowBackdrop);

            var seededJson = File.ReadAllText(expectedPath);
            var parsed = JsonSerializer.Deserialize<NotificationTemplateSet>(seededJson);
            Assert.NotNull(parsed);
            Assert.NotEmpty(parsed.EpisodeMatched.Fields);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void GetTemplates_WhenFieldsContainNulls_DropsNullEntriesAndBlanksNullText()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            File.WriteAllText(filePath, """
                {
                  "SeriesAdded": {
                    "Title": "Added",
                    "Fields": [null, { "Name": null, "Value": null }, { "Name": "Genres", "Value": "{series.genres}" }]
                  }
                }
                """);
            var provider = new NotificationTemplateProvider(filePath, new CapturingLogger<NotificationTemplateProvider>());

            var fields = provider.GetTemplates().SeriesAdded.Fields;

            Assert.Equal([("", ""), ("Genres", "{series.genres}")], fields.Select(field => (field.Name, field.Value)));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void GetTemplates_CachesByLastWriteTimeUtcAndLiveReloadsWithFileShareReadWrite()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            var logger = new CapturingLogger<NotificationTemplateProvider>();
            var provider = new NotificationTemplateProvider(filePath, logger);

            var first = provider.GetTemplates();
            var second = provider.GetTemplates();
            Assert.Same(first, second);

            var previousUtc = File.GetLastWriteTimeUtc(filePath);
            var updatedJson = """
                {
                  "EpisodeMatched": {
                    "Title": "Custom Episode: {series.title}",
                    "Color": "#112233",
                    "ShowPoster": false,
                    "ShowBackdrop": true,
                    "Fields": []
                  }
                }
                """;
            File.WriteAllText(filePath, updatedJson);
            File.SetLastWriteTimeUtc(filePath, previousUtc.AddSeconds(2));

            // Hold file open with ReadWrite sharing to confirm FileShare.ReadWrite opening works.
            using var editorLock = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            var reloaded = provider.GetTemplates();

            Assert.NotSame(first, reloaded);
            Assert.Equal("Custom Episode: {series.title}", reloaded.EpisodeMatched.Title);
            Assert.Equal("#112233", reloaded.EpisodeMatched.Color);
            Assert.False(reloaded.EpisodeMatched.ShowPoster);
            Assert.Equal("{embed.title}", reloaded.MovieMatched.Title);
            Assert.NotEmpty(reloaded.MovieMatched.Fields);
            Assert.Equal("#E67E22", reloaded.ManualInteractionNeeded.Color);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void GetTemplates_PartialJsonWithNumericColorAndNullKeys_FillsMissingKeysFromDefaults()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            File.WriteAllText(filePath, """
                {
                  // JSON comments and trailing commas supported
                  "EpisodeMatched": {
                    "Title": "Numeric Color Card",
                    "Color": 5763719,
                    "Fields": null,
                  },
                  "MovieMatched": null
                }
                """);

            var provider = new NotificationTemplateProvider(filePath, new CapturingLogger<NotificationTemplateProvider>());
            var loaded = provider.GetTemplates();

            Assert.Equal("Numeric Color Card", loaded.EpisodeMatched.Title);
            Assert.Equal("#57F287", loaded.EpisodeMatched.Color);
            Assert.NotNull(loaded.EpisodeMatched.Fields);
            Assert.Equal("#57F287", loaded.MovieMatched.Color);
            Assert.NotEmpty(loaded.MovieMatched.Fields);
            Assert.Equal("#57F287", loaded.SeriesAdded.Color);
            Assert.Equal("#E67E22", loaded.ManualInteractionNeeded.Color);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void GetTemplates_MalformedJsonWithNoPriorCache_LogsWarningAndReturnsDefaults()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            File.WriteAllText(filePath, "{ invalid json");
            var logger = new CapturingLogger<NotificationTemplateProvider>();
            var provider = new NotificationTemplateProvider(filePath, logger);

            var templates = provider.GetTemplates();

            Assert.Equal("{embed.title}", templates.EpisodeMatched.Title);
            Assert.Equal("#57F287", templates.EpisodeMatched.Color);
            Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void GetTemplates_MalformedJsonOrLockedFileAfterValidLoad_RetainsLastValidCacheAndRecoversWhenFixed()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            File.WriteAllText(filePath, """{ "EpisodeMatched": { "Title": "Valid Custom" } }""");
            var logger = new CapturingLogger<NotificationTemplateProvider>();
            var provider = new NotificationTemplateProvider(filePath, logger);

            var valid = provider.GetTemplates();
            Assert.Equal("Valid Custom", valid.EpisodeMatched.Title);

            var validUtc = File.GetLastWriteTimeUtc(filePath);
            File.WriteAllText(filePath, "{ broken");
            File.SetLastWriteTimeUtc(filePath, validUtc.AddSeconds(2));

            var duringMalformed = provider.GetTemplates();
            Assert.Same(valid, duringMalformed);
            Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);

            // Simulate transient exclusive lock during editing with a newer timestamp
            File.SetLastWriteTimeUtc(filePath, validUtc.AddSeconds(4));
            using (new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var duringLock = provider.GetTemplates();
                Assert.Same(valid, duringLock);
            }

            // Now fix the file keeping a new timestamp -> should recover without advancing cache past broken state
            File.WriteAllText(filePath, """{ "EpisodeMatched": { "Title": "Recovered Custom" } }""");
            File.SetLastWriteTimeUtc(filePath, validUtc.AddSeconds(6));

            var recovered = provider.GetTemplates();
            Assert.Equal("Recovered Custom", recovered.EpisodeMatched.Title);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void ResetToDefaults_OverwritesCustomFileAndRefreshesCache()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            File.WriteAllText(filePath, """{ "EpisodeMatched": { "Title": "Overridden", "Color": "#000000" } }""");
            var provider = new NotificationTemplateProvider(filePath, new CapturingLogger<NotificationTemplateProvider>());

            var custom = provider.GetTemplates();
            Assert.Equal("Overridden", custom.EpisodeMatched.Title);

            Assert.True(provider.TryResetToDefaults(out var reset));

            Assert.Equal("{embed.title}", reset.EpisodeMatched.Title);
            Assert.Equal("#57F287", reset.EpisodeMatched.Color);
            Assert.Same(reset, provider.GetTemplates());

            var diskSet = JsonSerializer.Deserialize<NotificationTemplateSet>(File.ReadAllText(filePath));
            Assert.NotNull(diskSet);
            Assert.Equal("{embed.title}", diskSet.EpisodeMatched.Title);
            Assert.Equal("#E67E22", diskSet.ManualInteractionNeeded.Color);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("{embed.title}", "{batch.title}")]
    [InlineData("New in {embed.title}", "New in {embed.title}")]
    public void GetTemplates_ShortensOnlyThePreviousDefaultBatchTitle(string savedTitle, string expectedTitle)
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            var templates = NotificationTemplateSet.CreateDefaults();
            templates.EpisodesBatched.Title = savedTitle;
            templates.EpisodesBatched.Fields = [new() { Name = "My field", Value = "{embed.title}", Inline = true }];
            var json = JsonSerializer.Serialize(templates);
            File.WriteAllText(filePath, json);
            var provider = new NotificationTemplateProvider(filePath, new CapturingLogger<NotificationTemplateProvider>());

            var loaded = provider.GetTemplates().EpisodesBatched;

            Assert.Equal(expectedTitle, loaded.Title);
            var field = Assert.Single(loaded.Fields);
            Assert.Equal("My field", field.Name);
            Assert.Equal("{embed.title}", field.Value);
            Assert.True(field.Inline);
            Assert.Equal(json, File.ReadAllText(filePath));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void GetTemplates_WhenMissing_IncludesEpisodesBatchedDefaults()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            var provider = new NotificationTemplateProvider(filePath, new CapturingLogger<NotificationTemplateProvider>());

            var templates = provider.GetTemplates();

            Assert.NotNull(templates.EpisodesBatched);
            Assert.Equal("{batch.title}", templates.EpisodesBatched.Title);
            Assert.Equal("{embed.status}", templates.EpisodesBatched.Description);
            Assert.Equal("#57F287", templates.EpisodesBatched.Color);
            Assert.True(templates.EpisodesBatched.ShowPoster);
            Assert.True(templates.EpisodesBatched.ShowBackdrop);
            Assert.Equal(6, templates.EpisodesBatched.Fields.Count);
            Assert.Equal("Overview", templates.EpisodesBatched.Fields[0].Name);
            Assert.Equal("{series.overview}", templates.EpisodesBatched.Fields[0].Value);
            Assert.False(templates.EpisodesBatched.Fields[0].Inline);
            Assert.Equal("Episodes", templates.EpisodesBatched.Fields[1].Name);
            Assert.Equal("{batch.episodes}", templates.EpisodesBatched.Fields[1].Value);
            Assert.True(templates.EpisodesBatched.Fields[1].Inline);
            Assert.Equal("Total Size", templates.EpisodesBatched.Fields[2].Name);
            Assert.Equal("{batch.total_size}", templates.EpisodesBatched.Fields[2].Value);
            Assert.True(templates.EpisodesBatched.Fields[2].Inline);
            Assert.Equal("Quality", templates.EpisodesBatched.Fields[3].Name);
            Assert.Equal("{batch.qualities}", templates.EpisodesBatched.Fields[3].Value);
            Assert.True(templates.EpisodesBatched.Fields[3].Inline);
            Assert.Equal("Groups", templates.EpisodesBatched.Fields[4].Name);
            Assert.Equal("{batch.groups}", templates.EpisodesBatched.Fields[4].Value);
            Assert.True(templates.EpisodesBatched.Fields[4].Inline);
            Assert.Equal("Links", templates.EpisodesBatched.Fields[5].Name);
            Assert.Equal("{links}", templates.EpisodesBatched.Fields[5].Value);
            Assert.False(templates.EpisodesBatched.Fields[5].Inline);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void GetTemplates_LegacyFourCardTemplatesJson_BackfillsEpisodesBatchedWithoutOverwritingUserEdits()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            File.WriteAllText(filePath, """
                {
                  "EpisodeMatched": {
                    "Title": "Custom Episode Title",
                    "Color": "#123456",
                    "ShowPoster": false,
                    "ShowBackdrop": false,
                    "Fields": [
                      { "Name": "Custom", "Value": "{episode.code}", "Inline": true }
                    ]
                  },
                  "MovieMatched": {
                    "Title": "Custom Movie",
                    "Color": "#654321",
                    "Fields": []
                  },
                  "SeriesAdded": {
                    "Title": "Custom Series",
                    "Color": "#ABCDEF",
                    "Fields": []
                  },
                  "ManualInteractionNeeded": {
                    "Title": "Custom Manual",
                    "Color": "#FEDCBA",
                    "Fields": []
                  }
                }
                """);

            var provider = new NotificationTemplateProvider(filePath, new CapturingLogger<NotificationTemplateProvider>());
            var loaded = provider.GetTemplates();

            Assert.Equal("Custom Episode Title", loaded.EpisodeMatched.Title);
            Assert.Equal("#123456", loaded.EpisodeMatched.Color);
            Assert.Single(loaded.EpisodeMatched.Fields);
            Assert.Equal("Custom Movie", loaded.MovieMatched.Title);
            Assert.Equal("Custom Series", loaded.SeriesAdded.Title);
            Assert.Equal("Custom Manual", loaded.ManualInteractionNeeded.Title);

            Assert.NotNull(loaded.EpisodesBatched);
            Assert.Equal("{batch.title}", loaded.EpisodesBatched.Title);
            Assert.Equal("{embed.status}", loaded.EpisodesBatched.Description);
            Assert.Equal("#57F287", loaded.EpisodesBatched.Color);
            Assert.Equal(6, loaded.EpisodesBatched.Fields.Count);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void TrySaveTemplates_ValidSet_WritesAtomicallyAndRefreshesCache()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            var provider = new NotificationTemplateProvider(filePath, new CapturingLogger<NotificationTemplateProvider>());
            var custom = NotificationTemplateSet.CreateDefaults();
            custom.EpisodeMatched.Title = "Saved: {series.title}";
            custom.SeriesAdded.Color = "#123456";

            Assert.True(provider.TrySaveTemplates(custom, out var saved));

            Assert.Same(saved, provider.GetTemplates());
            Assert.Empty(Directory.GetFiles(tempDir.FullName, "*.tmp"));

            var diskSet = JsonSerializer.Deserialize<NotificationTemplateSet>(File.ReadAllText(filePath));
            Assert.NotNull(diskSet);
            Assert.Equal("Saved: {series.title}", diskSet.EpisodeMatched.Title);
            Assert.Equal("#123456", diskSet.SeriesAdded.Color);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void TrySaveTemplates_NullFields_AreNormalisedToEmptyLists()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            var provider = new NotificationTemplateProvider(filePath, new CapturingLogger<NotificationTemplateProvider>());
            var custom = NotificationTemplateSet.CreateDefaults();
            custom.MovieMatched.Fields = null!;

            Assert.True(provider.TrySaveTemplates(custom, out var saved));

            Assert.NotNull(saved.MovieMatched.Fields);
            Assert.Empty(saved.MovieMatched.Fields);
            using var json = JsonDocument.Parse(File.ReadAllText(filePath));
            Assert.Equal(0, json.RootElement.GetProperty("MovieMatched").GetProperty("Fields").GetArrayLength());
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void TrySaveTemplates_WhenWriteFails_ReturnsFalseWithFallback()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            Directory.CreateDirectory(filePath);
            var provider = new NotificationTemplateProvider(filePath, new CapturingLogger<NotificationTemplateProvider>());

            Assert.False(provider.TrySaveTemplates(NotificationTemplateSet.CreateDefaults(), out var saved));

            Assert.NotNull(saved);
            Assert.Empty(Directory.GetFiles(tempDir.FullName, "*.tmp"));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void GetTemplates_WhenSeedWriteFails_LogsTheWriteWarningOnlyOnce()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-templates-");
        try
        {
            // A directory at the file path makes every write fail, like a read-only folder.
            var filePath = Path.Combine(tempDir.FullName, "templates.json");
            Directory.CreateDirectory(filePath);
            var logger = new CapturingLogger<NotificationTemplateProvider>();
            var provider = new NotificationTemplateProvider(filePath, logger);

            var first = provider.GetTemplates();
            var second = provider.GetTemplates();

            Assert.Equal("{embed.title}", first.EpisodeMatched.Title);
            Assert.Equal("{embed.title}", second.EpisodeMatched.Title);
            Assert.Single(logger.Entries, entry =>
                entry.Level == LogLevel.Warning
                && entry.Message.StartsWith("Failed to write notification templates", StringComparison.Ordinal));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Validate_DefaultSet_ReturnsNoErrors() =>
        Assert.Empty(NotificationTemplateProvider.Validate(NotificationTemplateSet.CreateDefaults()));

    [Fact]
    public void Validate_ReportsFieldKeyedErrorsPerCard()
    {
        var set = NotificationTemplateSet.CreateDefaults();
        set.EpisodeMatched = null!;
        set.MovieMatched.Color = "#ZZZ";
        set.SeriesAdded.Fields =
        [
            null!,
            new() { Name = "ok", Value = " " },
            new() { Name = "", Value = "ok" },
        ];
        set.ManualInteractionNeeded.Fields = null!;
        set.EpisodesBatched.Fields = Enumerable.Range(0, 26)
            .Select(i => new NotificationTemplateField { Name = "n", Value = "v" })
            .ToList();

        var errors = NotificationTemplateProvider.Validate(set);

        Assert.Equal(
            new[]
            {
                "EpisodeMatched", "MovieMatched.Color", "EpisodesBatched.Fields",
                "SeriesAdded.Fields[0]", "SeriesAdded.Fields[1].Value", "SeriesAdded.Fields[2].Name",
            }.Order(),
            errors.Keys.Order());
        Assert.All(errors.Values, messages => Assert.NotEmpty(messages));
    }

    [Theory]
    [InlineData("#57F287")]
    [InlineData("#abc")]
    [InlineData("0x57F287")]
    [InlineData("57F287")]
    [InlineData("5763719")]
    [InlineData("")]
    [InlineData(null)]
    public void Validate_AcceptsEveryDocumentedColourForm(string? colour)
    {
        var set = NotificationTemplateSet.CreateDefaults();
        set.EpisodeMatched.Color = colour;

        Assert.Empty(NotificationTemplateProvider.Validate(set));
    }

    [Fact]
    public void TrySaveTemplates_AfterInitialSeedFailure_ClearsSeedFailedFlag()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-seed-reset-");
        try
        {
            // Point at a path whose parent is an existing file so the first seed fails with IOException.
            var blockingFile = Path.Combine(tempDir.FullName, "blocker");
            File.WriteAllText(blockingFile, "not a directory");
            var blockedPath = Path.Combine(blockingFile, "templates.json");

            var provider = new NotificationTemplateProvider(blockedPath, new CapturingLogger<NotificationTemplateProvider>());
            _ = provider.GetTemplates();

            // Remove the blocking file and create a writable directory at the same path.
            File.Delete(blockingFile);
            Directory.CreateDirectory(blockingFile);

            // While _seedFailed is true, GetTemplates alone stays in fallback mode; TrySaveTemplates must clear it.
            Assert.True(provider.TrySaveTemplates(NotificationTemplateSet.CreateDefaults(), out _));
            Assert.True(File.Exists(blockedPath));

            // Deleting the file afterwards should allow GetTemplates to auto-seed again.
            File.Delete(blockedPath);
            _ = provider.GetTemplates();
            Assert.True(File.Exists(blockedPath));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    private sealed class StubApplicationPaths(string configurationsPath) : IApplicationPaths
    {
        public string ApplicationPath => configurationsPath;
        public string DataPath => configurationsPath;
        public string ImagesPath => configurationsPath;
        public string PluginsPath => configurationsPath;
        public string DatabasePath => configurationsPath;
        public string CachePath => configurationsPath;
        public string StreamCachePath => configurationsPath;
        public string ThemesPath => configurationsPath;
        public string ConfigurationsPath => configurationsPath;
        public string LogsPath => configurationsPath;
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public ConcurrentQueue<LogEntry> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), exception));
        }

        public sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}
