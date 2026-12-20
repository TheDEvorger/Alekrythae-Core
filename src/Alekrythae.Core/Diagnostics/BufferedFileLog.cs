using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace AlekrythaeCore.Diagnostics;

/// <summary>Bounded diagnostic logging, batched off the UI thread. Gameplay never waits for log I/O.</summary>
internal sealed class BufferedFileLog
{
    private static readonly SemaphoreSlim FileAccess = new(1, 1);
    private readonly Channel<string> _entries = Channel.CreateBounded<string>(new BoundedChannelOptions(256)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait,
        AllowSynchronousContinuations = false
    });
    private readonly string _path;
    private readonly Task _worker;
    private int _dropped;
    public BufferedFileLog(string path) { _path = path; _worker = Task.Run(DrainAsync); }

    public void Write(string message)
    {
        if (message.Length > 8192) message = message[..8192] + " [truncated]";
        if (!_entries.Writer.TryWrite($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\n"))
            Interlocked.Increment(ref _dropped);
    }

    public Task CompleteAsync() { _entries.Writer.TryComplete(); return _worker; }

    private async Task DrainAsync()
    {
        while (await _entries.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            var batch = new StringBuilder();
            int dropped = Interlocked.Exchange(ref _dropped, 0);
            if (dropped > 0) batch.AppendLine($"[diagnostics] {dropped} messages dropped (queue full)");
            for (int i = 0; i < 64 && _entries.Reader.TryRead(out string? entry); i++) batch.Append(entry);
            await FileAccess.WaitAsync().ConfigureAwait(false);
            try
            {
                if (File.Exists(_path) && new FileInfo(_path).Length >= 1024 * 1024)
                    File.WriteAllText(_path, string.Empty);
                File.AppendAllText(_path, batch.ToString());
            }
            catch { /* Diagnostics must not interrupt an app or prevent shutdown. */ }
            finally { FileAccess.Release(); }
        }
    }
}
