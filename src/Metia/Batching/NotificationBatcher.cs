using Microsoft.Extensions.Logging;
using Metia.Configuration;
using Metia.Discord;
using Metia.Notifications;
using Metia.Templates;

namespace Metia.Services;

/// <summary>
/// Per-key debounced notification batcher backed by <see cref="TimeProvider"/> for deterministic scheduling.
/// </summary>
public sealed class NotificationBatcher<TItem> : IDisposable
    where TItem : IBatchItem
{
    /// <summary>
    /// Hard safety ceiling on items accumulated in a single batch before forcing an immediate flush.
    /// </summary>
    public const int MaxBatchSize = 50;

    private readonly object _sync = new();
    private readonly Dictionary<string, Batch> _batches = new(StringComparer.Ordinal);
    private readonly Action<DeliveryWork> _emit;
    private readonly Action<Reservation?> _release;
    private readonly Func<Reservation, bool> _isCurrent;
    private readonly Func<IReadOnlyList<TItem>, NotificationEnvelope> _formatBatch;
    private readonly Func<IReadOnlyList<TItem>, IReadOnlyList<TItem>>? _refresh;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger? _logger;
    private int _inFlightEmits;
    private bool _disposed;

    /// <summary>
    /// Initialises a new instance of the <see cref="NotificationBatcher{TItem}"/> class.
    /// </summary>
    /// <param name="emit">Callback invoked outside locks to emit each resulting <see cref="NotificationEnvelope"/>.</param>
    /// <param name="formatBatch">Formatter invoked when a batch reaches <c>MinimumBatchSize</c>.</param>
    /// <param name="timeProvider">Time provider for debounce and max-wait timers (defaults to <see cref="TimeProvider.System"/>).</param>
    /// <param name="logger">Optional logger.</param>
    public NotificationBatcher(
        Action<NotificationEnvelope> emit,
        Func<IReadOnlyList<TItem>, NotificationEnvelope> formatBatch,
        TimeProvider? timeProvider = null,
        ILogger? logger = null)
        : this(work => emit(work.Envelope), formatBatch, _ => { }, _ => true, timeProvider, logger)
    {
        ArgumentNullException.ThrowIfNull(emit);
    }

    internal NotificationBatcher(
        Action<DeliveryWork> emit,
        Func<IReadOnlyList<TItem>, NotificationEnvelope> formatBatch,
        Action<Reservation?> release,
        Func<Reservation, bool> isCurrent,
        TimeProvider? timeProvider = null,
        ILogger? logger = null,
        Func<IReadOnlyList<TItem>, IReadOnlyList<TItem>>? refresh = null)
    {
        ArgumentNullException.ThrowIfNull(emit);
        ArgumentNullException.ThrowIfNull(formatBatch);

        _emit = emit;
        _release = release;
        _isCurrent = isCurrent;
        _formatBatch = formatBatch;
        _refresh = refresh;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <summary>
    /// Enqueues an item into the batch for its <see cref="IBatchItem.BatchKey"/>, resetting the debounce deadline up to <c>MaxWaitSeconds</c>.
    /// </summary>
    /// <param name="item">Item to batch.</param>
    /// <param name="settings">Active batching configuration.</param>
    public void Add(TItem item, MetiaConfiguration.BatchingConfiguration settings)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(settings);

        var windowSeconds = Math.Clamp(settings.WindowSeconds, 5, 300);
        var maxWaitSeconds = Math.Clamp(Math.Max(settings.MaxWaitSeconds, windowSeconds), 5, 600);
        var minimumBatchSize = Math.Clamp(settings.MinimumBatchSize, 2, MaxBatchSize);

        Batch? batchToFlush = null;

        lock (_sync)
        {
            if (_disposed)
            {
                _release(item.Owner);
                return;
            }

            var now = _timeProvider.GetUtcNow();
            if (!_batches.TryGetValue(item.BatchKey, out var batch))
            {
                batch = new Batch(item.BatchKey, now + TimeSpan.FromSeconds(maxWaitSeconds));
                _batches[item.BatchKey] = batch;
            }

            batch.Items.Add(item);
            _logger?.LogDebug("Metia buffering {Kind} operation={Operation} count={Count}",
                item.SingleEnvelope.Trace.Kind, item.SingleEnvelope.Trace.Operation, batch.Items.Count);
            batch.MinimumBatchSize = minimumBatchSize;

            if (batch.Items.Count >= MaxBatchSize)
            {
                _batches.Remove(item.BatchKey);
                batch.DisposeTimer();
                _inFlightEmits++;
                batchToFlush = batch;
            }
            else
            {
                var debounceDeadline = now + TimeSpan.FromSeconds(windowSeconds);
                batch.NextDeadline = debounceDeadline <= batch.MaxWaitDeadline
                    ? debounceDeadline
                    : batch.MaxWaitDeadline;

                var delay = batch.NextDeadline - now;
                if (delay <= TimeSpan.Zero)
                {
                    _batches.Remove(item.BatchKey);
                    batch.DisposeTimer();
                    _inFlightEmits++;
                    batchToFlush = batch;
                }
                else if (batch.Timer is null)
                {
                    batch.Timer = _timeProvider.CreateTimer(OnTimerFired, batch, delay, Timeout.InfiniteTimeSpan);
                }
                else
                {
                    batch.Timer.Change(delay, Timeout.InfiniteTimeSpan);
                }
            }
        }

        if (batchToFlush is not null)
            EmitBatch(batchToFlush);
    }

    /// <summary>
    /// Flushes all currently buffered batches immediately and waits for any in-flight timer flushes to finish.
    /// </summary>
    public void FlushAll()
    {
        List<Batch> pending;

        lock (_sync)
        {
            if (_batches.Count == 0)
            {
                while (_inFlightEmits > 0)
                    Monitor.Wait(_sync);

                return;
            }

            pending = [.. _batches.Values];
            _batches.Clear();
            _inFlightEmits += pending.Count;

            foreach (var batch in pending)
                batch.DisposeTimer();
        }

        foreach (var batch in pending)
            EmitBatch(batch);

        lock (_sync)
        {
            while (_inFlightEmits > 0)
                Monitor.Wait(_sync);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            foreach (var batch in _batches.Values)
            {
                batch.DisposeTimer();
                foreach (var item in batch.Items)
                    _release(item.Owner);
            }
            _batches.Clear();
        }
    }

    private void OnTimerFired(object? state)
    {
        if (state is not Batch batch)
            return;

        lock (_sync)
        {
            if (_disposed
                || !_batches.TryGetValue(batch.Key, out var current)
                || !ReferenceEquals(current, batch))
            {
                return;
            }

            var remaining = batch.NextDeadline - _timeProvider.GetUtcNow();
            if (remaining > TimeSpan.Zero)
            {
                batch.Timer?.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }

            _batches.Remove(batch.Key);
            batch.DisposeTimer();
            _inFlightEmits++;
        }

        EmitBatch(batch);
    }

    private void EmitBatch(Batch batch)
    {
        try
        {
            var active = new List<TItem>();
            foreach (var item in batch.Items)
            {
                if (item.Owner is not { } owner || _isCurrent(owner))
                    active.Add(item);
                else
                    _release(owner);
            }

            var current = active.Count > 0 && _refresh is not null ? _refresh(active) : active;
            if (current.Count >= batch.MinimumBatchSize && current.All(item => item.CanSummarize))
            {
                NotificationEnvelope? envelope = null;
                try
                {
                    var kind = current[0].SingleEnvelope.Trace.Kind;
                    envelope = _formatBatch(current) with { Trace = NotificationTrace.Create(kind + "Batch", batch.Key) };
                }
                catch (Exception ex)
                {
                    _logger?.LogError("Metia batch formatting failed count={Count} error={Error}", current.Count, ex.GetType().Name);
                }

                if (envelope is not null)
                {
                    foreach (var item in current)
                        _logger?.LogDebug("Metia batched operation={Operation} into batch={Batch}", item.SingleEnvelope.Trace.Operation, envelope.Trace.Operation);
                    _emit(BuildSummary(current, envelope));
                    return;
                }
            }

            foreach (var item in current)
                _emit(new DeliveryWork(item.SingleEnvelope, item.Owner is { } member ? [member] : []));
        }
        catch (Exception ex)
        {
            foreach (var item in batch.Items)
                _release(item.Owner);
            _logger?.LogError("Metia batch failed count={Count} error={Error}", batch.Items.Count, ex.GetType().Name);
        }
        finally
        {
            lock (_sync)
            {
                _inFlightEmits--;
                if (_inFlightEmits == 0)
                    Monitor.PulseAll(_sync);
            }
        }
    }

    private DeliveryWork BuildSummary(IReadOnlyList<TItem> items, NotificationEnvelope envelope) =>
        new(envelope, items.Select(item => item.Owner).OfType<Reservation>().ToArray(), active =>
        {
            var remaining = items.Where(item => item.Owner is not { } owner || active.Contains(owner.Owner)).ToArray();
            if (remaining.Length == 0)
                return null;
            if (remaining.Length == 1)
                return new DeliveryWork(remaining[0].SingleEnvelope, remaining.Select(item => item.Owner).OfType<Reservation>().ToArray());
            return BuildSummary(remaining, _formatBatch(remaining) with { Trace = envelope.Trace });
        });

    private sealed class Batch(string key, DateTimeOffset maxWaitDeadline)
    {
        public string Key { get; } = key;
        public DateTimeOffset MaxWaitDeadline { get; } = maxWaitDeadline;
        public DateTimeOffset NextDeadline { get; set; }
        public int MinimumBatchSize { get; set; } = 2;
        public List<TItem> Items { get; } = [];
        public ITimer? Timer { get; set; }

        public void DisposeTimer()
        {
            Timer?.Dispose();
            Timer = null;
        }
    }
}
