using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AlekrythaeCore.Bridge;
using AlekrythaeCore.Storage;
using Microsoft.Web.WebView2.Core;

namespace AlekrythaeCore;

public partial class CosmicGate
{
    private readonly SandboxPathPolicy _paths;
    private readonly IStorageApiService[] _storageServices;
    private readonly SerialWorkQueue _requests;
    private readonly RootStorageLease _storageLease;
    private int _documentGeneration;
    private bool _drainingClose;
    private bool _canClose;

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_isClosing) return;
        try
        {
            if (!IsTrustedBridgeSource(e.Source))
            {
                AppendWebLog("blocked web message from untrusted source: " + e.Source);
                return;
            }
            string raw = e.WebMessageAsJson;
            BridgeMessage message = BridgeMessage.Parse(raw);
            if (string.Equals(message.Operation, "core.log", StringComparison.OrdinalIgnoreCase))
            {
                AppendWebLog("js: " + message.Data);
                return;
            }
            int generation = Volatile.Read(ref _documentGeneration);
            string memoryPath = _memoryPath;
            if (!_requests.TryEnqueue(() => _storageLease.RunAsync(() => ProcessBridgeMessageAsync(message, generation, memoryPath)), raw.Length * 4L))
            {
                if (message.Id != null) SendResponse(message.Id, new { ok = false, error = "core_busy" });
                else if (message.Operation == "save") AppendWebLog("legacy save rejected: core_busy");
            }
        }
        catch (Exception ex) { AppendWebLog("bridge receive failed: " + ex.Message); }
    }

    private async Task ProcessBridgeMessageAsync(BridgeMessage message, int generation, string memoryPath)
    {
        // A queued callback from an old document must never resolve a new page's request ID.
        if (generation != Volatile.Read(ref _documentGeneration)) return;
        try
        {
            if (string.Equals(message.Operation, "app.exit", StringComparison.OrdinalIgnoreCase))
            {
                await Dispatcher.InvokeAsync(() => HandleHostExitRequest(message.Id));
                return;
            }
            if (message.Id == null)
            {
                if (message.Operation == "save")
                {
                    _paths.Demand(memoryPath);
                    AtomicFile.WriteText(memoryPath, message.Data ?? "{}");
                }
                else if (message.Operation == "reveal" && File.Exists(memoryPath))
                    await Dispatcher.InvokeAsync(() => Process.Start("explorer.exe", $"/select,\"{memoryPath}\""));
                return;
            }
            foreach (IStorageApiService service in _storageServices)
            {
                if (!service.TryHandleApi(message.Operation, message.Payload, out object result)) continue;
                await ReplyAsync(message.Id, result, generation).ConfigureAwait(false);
                return;
            }
            if (message.Operation is "data.import" or "data.export")
            {
                object result = await _dataTransferService.ExecuteAsync(message.Operation).ConfigureAwait(false);
                await ReplyAsync(message.Id, result, generation).ConfigureAwait(false);
                return;
            }
            // Native dialogs, WebView2 and WPF are apartment-bound. Await them in this
            // same FIFO so import/export, file operations and reload cannot overtake saves.
            await Dispatcher.InvokeAsync(() => HandleApiRequest(message.Operation, message.Id, message.Payload));
        }
        catch (Exception ex)
        {
            if (message.Id != null)
            {
#if DEBUG
                await ReplyAsync(message.Id, new { ok = false, error = ex.Message }, generation).ConfigureAwait(false);
#else
                await ReplyAsync(message.Id, new { ok = false, error = "operation_failed" }, generation).ConfigureAwait(false);
#endif
            }
            else AppendWebLog("legacy bridge failed: " + ex.GetType().Name);
        }
    }

    private async Task ReplyAsync(string id, object result, int generation)
    {
        await Dispatcher.InvokeAsync(() =>
        {
            if (generation == Volatile.Read(ref _documentGeneration)) SendResponse(id, result);
        });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _canClose) return;
        e.Cancel = true;
        if (_drainingClose) return;
        _drainingClose = true;
        _isClosing = true;
        _powerStateChangePending = false;
        // The dispatcher remains alive while the worker drains accepted writes.
        _ = FinishCloseAsync();
    }

    private async Task FinishCloseAsync()
    {
        await _requests.CompleteAsync();
        _storageLease.Dispose();
        await _webLog.CompleteAsync();
        _canClose = true;
        // Even an already-empty queue may complete synchronously inside OnClosing.
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        Close();
    }
}
