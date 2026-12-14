using System.Reflection;
using System.Runtime.CompilerServices;
using Metia.Discord;
using Metia.Notifications;
using Shoko.Abstractions.FileSystem;
using Shoko.Abstractions.FileSystem.Services;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Release;
using Shoko.Abstractions.Video.Hashing;

namespace Metia.Tests.Notifications;

public class NotificationIdentityTests
{
    [Fact]
    public void ManualAndAutomaticMatches_ShareSubjectAndDeliveryScope()
    {
        var video = Video(42, "abc");
        var release = Release(Link(11));
        var manual = NotificationIdentity.Resolve(new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = release })!;
        var automatic = NotificationIdentity.Resolve(new VideoReleaseSearchCompletedEventArgs
        {
            Video = video, ReleaseInfo = release, IsSaved = true, IsAutomatic = true, IsCancelled = false,
            SelectedProvider = (ReleaseProviderInfo)RuntimeHelpers.GetUninitializedObject(typeof(ReleaseProviderInfo)),
            AttemptedProviders = [], Exception = null, StartedAt = default, CompletedAt = default,
        })!;
        Assert.Equal(manual, automatic);
        const string url = "https://discord.com/api/webhooks/123/private-token";
        var key = manual.ForDelivery(url, "Matched", 1);
        Assert.NotNull(key);
        Assert.DoesNotContain("private-token", key.ToString());
        Assert.Equal(key, automatic.ForDelivery(url.Replace("private-token", "new-token"), "Matched", 1));
        Assert.NotEqual(key, manual.ForDelivery(url.Replace("123", "124"), "Matched", 1));
        Assert.NotEqual(key, manual.ForDelivery(url, "MappingFailed", 1));
        Assert.NotEqual(key, manual.ForDelivery(url, "Matched", 2));
        Assert.NotEqual(key, manual.ForDelivery(url + "?thread_id=99", "Matched", 1));
        Assert.Null(manual.ForDelivery("https://discord.com/api/webhooks/no-id", "Matched", 1));
    }

    [Fact]
    public void HashedFile_BridgesDetectionLocalIdAndContent()
    {
        var folder = Stub<IManagedFolder>(("ID", 9));
        var detected = NotificationIdentity.Resolve(new VideoFileDetectedEventArgs(@"Show\Ep.mkv",
            new FileSystemEntry(Stub<IFileSystem>(), "/media/Show/Ep.mkv", false), folder))!;
        var hashed = NotificationIdentity.Resolve(new VideoFileHashedEventArgs("/Show/Ep.mkv", folder,
            Stub<IVideoFile>(), Video(42, " abc "))
        {
            IsNewFile = true, IsNewVideo = true, SkipEvents = false, UsedExistingHashes = false, Hashes = [],
        })!;
        Assert.Equal(detected.Subject, hashed.Subject);
        Assert.DoesNotContain("Ep.mkv", hashed.Subject);
        Assert.Equal(Matched(Video(42, null)).Subject, hashed.LocalVideo);
        Assert.Equal(Matched(Video(99, "ABC")).Subject, hashed.Video);
        Assert.NotEqual(Matched(Video(42, "ABC", 200)).Subject, hashed.Video);
    }

    [Fact]
    public void DeletingOneCopy_DoesNotRemoveTheVideo()
    {
        var a = Stub<IVideoFile>(("ID", 1));
        var b = Stub<IVideoFile>(("ID", 2));
        var video = Stub<IVideo>(("LocalID", 42), ("Files", new[] { b }));
        var first = new VideoFileEventArgs("Ep.mkv", Stub<IManagedFolder>(("ID", 1)), a, video);
        var second = new VideoFileEventArgs("Ep.mkv", Stub<IManagedFolder>(("ID", 2)), b, video);
        var left = NotificationIdentity.Resolve(first)!;
        var right = NotificationIdentity.Resolve(second)!;
        Assert.NotEqual(left.Subject, right.Subject);
        Assert.Equal(left.Video, right.Video);
        Assert.Same(b, DiscordEmbedFormatter.FindKeptCopy(first));
        Assert.Null(DiscordEmbedFormatter.FindKeptCopy(second));
    }

    [Fact]
    public void Relocation_PreservesOldAndNewFileKeysAndVideo()
    {
        var video = Video(42, "abc");
        var folder = Stub<IManagedFolder>(("ID", 9));
        var file = Stub<IVideoFile>();
        var move = NotificationIdentity.Resolve(new VideoFileRelocatedEventArgs(
            "new/Ep.mkv", folder, "old/Ep.mkv", folder, file, video, [], [], []))!;
        var old = NotificationIdentity.Resolve(new VideoFileEventArgs("old/Ep.mkv", folder, file, video))!;
        var renamed = NotificationIdentity.Resolve(new VideoFileEventArgs("new/ep.mkv", folder, file, video))!;
        Assert.Equal(old.Subject, move.PreviousFile);
        Assert.NotEqual(old.Subject, move.Subject);
        Assert.Equal(old.Video, move.Video);
        Assert.Equal(OperatingSystem.IsWindows(), move.Subject == renamed.Subject);
    }

    [Fact]
    public void MissingIdentifiers_DoNotCreateSharedFallbackKeys()
    {
        Assert.Null(NotificationIdentity.Resolve(new VideoReleaseSavedEventArgs { Video = Video(0, null), ReleaseInfo = Release() }));
        Assert.Null(NotificationIdentity.Resolve(new VideoFileEventArgs("Ep.mkv", Stub<IManagedFolder>(), Stub<IVideoFile>(), Video(3, "ABC"))));
        Assert.Null(NotificationIdentity.Resolve(new object()));
        Assert.Empty(NotificationIdentity.MappingFingerprint(Release()));
    }

    [Fact]
    public void ReleaseDeleted_WithoutVideoUsesAvailableContentHash()
    {
        var hash = Stub<IHashDigest>(("Type", "ED2K"), ("Value", "abc"));
        var deleted = NotificationIdentity.Resolve(new VideoReleaseDeletedEventArgs
        {
            Video = null, NewReleaseInfo = null,
            ReleaseInfo = Stub<IReleaseInfo>(("FileSize", 100L), ("Hashes", new[] { hash })),
        });
        Assert.Equal(Matched(Video(42, "ABC")).Subject, deleted?.Subject);
    }

    [Fact]
    public void Mapping_CompanionSeriesDoesNotChangeEpisodeIdentity()
    {
        var link = Stub<IReleaseVideoCrossReference>(("PercentageEnd", 100), ("IDs", new[]
        {
            MetadataGuid.For("tmdb", "episode", "11"),
            MetadataGuid.For("tmdb", "series", "9"),
        }));
        Assert.Equal(NotificationIdentity.MappingFingerprint(Release(Link(11))), NotificationIdentity.MappingFingerprint(Release(link)));
        Assert.Empty(NotificationIdentity.MappingFingerprint(Release(Link(9, type: "series"))));
    }

    [Fact]
    public void Mapping_UsesStableTargetsAndRanges()
    {
        var first = Link(11);
        var second = Link(12);
        var expected = NotificationIdentity.MappingFingerprint(Release(first, second));
        Assert.NotEmpty(expected);
        Assert.Equal(expected, NotificationIdentity.MappingFingerprint(Release(second, first)));
        Assert.NotEqual(expected, NotificationIdentity.MappingFingerprint(Release(first, Link(13))));
        Assert.NotEqual(expected, NotificationIdentity.MappingFingerprint(Release(first, Link(12, 50))));
        Assert.NotEqual(expected, NotificationIdentity.MappingFingerprint(Release(first, Link(12, type: "movie"))));
    }

    private static NotificationIdentity Matched(IVideo video) =>
        NotificationIdentity.Resolve(new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = Release() })!;

    private static IVideo Video(int id, string? hash, long size = 100) =>
        Stub<IVideo>(("LocalID", id), ("ED2K", hash), ("Size", size));

    private static IReleaseInfo Release(params IReleaseVideoCrossReference[] links) =>
        Stub<IReleaseInfo>(("CrossReferences", links));

    private static IReleaseVideoCrossReference Link(int id, int end = 100, string type = "episode") =>
        Stub<IReleaseVideoCrossReference>(("PercentageEnd", end), ("IDs", new[] { MetadataGuid.For("tmdb", type, id.ToString()) }));

    private static T Stub<T>(params (string Name, object? Value)[] properties) where T : class
    {
        var result = DispatchProxy.Create<T, Properties>();
        ((Properties)(object)result).Values = properties.ToDictionary(x => "get_" + x.Name, x => x.Value);
        return result;
    }

    private class Properties : DispatchProxy
    {
        public Dictionary<string, object?> Values { get; set; } = [];

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            Values.TryGetValue(method!.Name, out var value) ? value :
                method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
    }
}
