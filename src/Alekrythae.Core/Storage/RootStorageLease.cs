using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AlekrythaeCore.Storage;

/// <summary>Windows opened from the same app folder share a storage boundary, including import/export.</summary>
internal sealed class RootStorageLease : IDisposable
{
    private sealed class Entry { public readonly SemaphoreSlim Mutex = new(1, 1); public int Users; }
    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _root;
    private readonly Entry _entry;
    private bool _disposed;

    public RootStorageLease(string root)
    {
        _root = new SandboxPathPolicy(root).Root;
        lock (Entries)
        {
            if (!Entries.TryGetValue(_root, out Entry? entry)) Entries.Add(_root, entry = new Entry());
            _entry = entry;
            _entry.Users++;
        }
    }

    public async Task RunAsync(Func<Task> work)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _entry.Mutex.WaitAsync().ConfigureAwait(false);
        try { await work().ConfigureAwait(false); }
        finally { _entry.Mutex.Release(); }
    }

    // The owning request queue must be drained before releasing its lease.
    public void Dispose()
    {
        lock (Entries)
        {
            if (_disposed) return;
            _disposed = true;
            if (--_entry.Users != 0) return;
            Entries.Remove(_root);
            _entry.Mutex.Dispose();
        }
    }
}
