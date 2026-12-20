using System;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace AlekrythaeCore.Bridge;

/// <summary>A single worker preserves bridge order without blocking the dispatcher or spawning a task per request.</summary>
internal sealed class SerialWorkQueue
{
    private readonly object _sync = new();
    private readonly Channel<Work> _channel;
    private readonly long _maxBytes;
    private readonly Action<Exception> _onError;
    private long _bytes;
    private bool _completed;
    public Task Completion { get; }

    public SerialWorkQueue(Action<Exception> onError, int capacity = 128, long maxBytes = 64 * 1024 * 1024)
    {
        if (capacity < 1 || maxBytes < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _onError = onError;
        _maxBytes = maxBytes;
        _channel = Channel.CreateBounded<Work>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
            AllowSynchronousContinuations = false
        });
        Completion = Task.Run(RunAsync);
    }

    public bool TryEnqueue(Func<Task> action, long estimatedBytes = 0)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (estimatedBytes < 0) throw new ArgumentOutOfRangeException(nameof(estimatedBytes));
        lock (_sync)
        {
            if (_completed || estimatedBytes > _maxBytes - _bytes) return false;
            if (!_channel.Writer.TryWrite(new Work(action, estimatedBytes))) return false;
            _bytes += estimatedBytes;
            return true;
        }
    }

    public Task CompleteAsync()
    {
        lock (_sync)
        {
            _completed = true;
            _channel.Writer.TryComplete();
        }
        return Completion;
    }

    private async Task RunAsync()
    {
        await foreach (Work work in _channel.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try { await work.Action().ConfigureAwait(false); }
            catch (Exception ex) { try { _onError(ex); } catch { } }
            finally { lock (_sync) _bytes -= work.Bytes; }
        }
    }

    private sealed record Work(Func<Task> Action, long Bytes);
}
