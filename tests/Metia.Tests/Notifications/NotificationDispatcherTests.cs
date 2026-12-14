using Microsoft.Extensions.Logging.Abstractions;
using Metia.History;
using Metia.Notifications;
using Metia.Tests.Services;

namespace Metia.Tests.Notifications;

public sealed class NotificationDispatcherTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("metia-dispatch-");
    private readonly FakeTimeProvider _clock = new();
    private readonly NotificationHistoryStore _db;
    private readonly NotificationDeduplicator _owners;
    private readonly DeliveryKey _key;
    private string Database => Path.Combine(_root.FullName, "history.db3");

    public NotificationDispatcherTests()
    {
        _db = Open();
        _owners = new(_db, _clock, NullLogger.Instance);
        var transition = new VideoLifecycleTracker(_db).Observe(new("video:1", "video:1", "video:1"), new(Lifecycle.Unmatched));
        _key = new(123, null, "MappingFailed", transition.Subject, transition.Generation);
    }

    private NotificationHistoryStore Open() => new(Database, NullLogger<NotificationHistoryStore>.Instance, _clock);

    public void Dispose()
    {
        _db.Dispose();
        _root.Delete(true);
    }

    [Fact]
    public void ConcurrentDuplicates_OnlyOneOwnerAndNoPrematureReceipt()
    {
        var attempts = Enumerable.Range(0, 100).AsParallel().Select(_ => _owners.TryReserve(_key)).ToArray();
        var owner = Assert.Single(attempts.OfType<Reservation>());
        Assert.False(_db.WasDelivered(_key));
        _owners.Complete(owner, true);
        Assert.True(_db.WasDelivered(_key));
        Assert.Null(_owners.TryReserve(_key));
    }

    [Fact]
    public void StaleCompletion_CannotReleaseOrConfirmReplacement()
    {
        var old = _owners.TryReserve(_key)!;
        _owners.Complete(old, false);
        var current = _owners.TryReserve(_key)!;
        _owners.Complete(old, true);
        Assert.False(_db.WasDelivered(_key));
        Assert.Null(_owners.TryReserve(_key));
        _owners.Complete(current, false);
        Assert.NotNull(_owners.TryReserve(_key));
    }

    [Fact]
    public void Restart_RetainsSuccessButNoPendingLocks()
    {
        var other = _key with { Thread = 7 };
        _owners.Complete(_owners.TryReserve(_key)!, true);
        Assert.NotNull(_owners.TryReserve(other));
        _db.Dispose();
        using var reopened = Open();
        var owners = new NotificationDeduplicator(reopened, _clock, NullLogger.Instance);
        Assert.Null(owners.TryReserve(_key));
        Assert.NotNull(owners.TryReserve(other));
    }

    [Fact]
    public void LocalPromotion_KeepsPendingOwnerAndConfirmsCanonicalKey()
    {
        var pending = _owners.TryReserve(_key)!;
        var enriched = new VideoLifecycleTracker(_db).Observe(new("ed2k:A:100", "ed2k:A:100", "video:1"), new(Lifecycle.Unmatched));
        var promoted = _key with { Subject = enriched.Subject };
        Assert.Null(_owners.TryReserve(promoted));
        _owners.Complete(pending, true);
        Assert.True(_db.WasDelivered(promoted));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Promotion_DisarmsPendingRetryIfOtherIdentityAlreadyDelivered(bool localPending)
    {
        var tracker = new VideoLifecycleTracker(_db);
        const string hash = "ed2k:A:100";
        tracker.Observe(new(hash, hash), new(Lifecycle.Unmatched));
        var canonical = _key with { Subject = hash };
        var owner = _owners.TryReserve(localPending ? _key : canonical)!;
        _db.Confirm(localPending ? canonical : _key, _clock.GetUtcNow());
        Assert.True(_owners.IsCurrent(owner));
        tracker.Observe(new(hash, hash, "video:1"), new(Lifecycle.Unmatched));
        Assert.False(_owners.IsCurrent(owner));
        _owners.Complete(owner, false);
        Assert.True(_db.WasDelivered(canonical));
    }

    [Fact]
    public void ReceiptFailure_KeepsSuccessGuard()
    {
        var pending = _owners.TryReserve(_key)!;
        _db.Dispose();
        _owners.Complete(pending, true);
        Assert.Null(_owners.TryReserve(_key));
    }

    [Fact]
    public void Cooldown_StartsAtConfirmation()
    {
        var pending = _owners.TryReserve(_key, TimeSpan.FromMinutes(10))!;
        _clock.Advance(TimeSpan.FromMinutes(15));
        Assert.Null(_owners.TryReserve(_key));
        _owners.Complete(pending, true);
        Assert.Null(_owners.TryReserve(_key));
        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.NotNull(_owners.TryReserve(_key, TimeSpan.FromMinutes(10)));
    }
}
