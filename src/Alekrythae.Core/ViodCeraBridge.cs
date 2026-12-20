using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace AlekrythaeCore
{
    internal sealed class ViodCeraBridge : IDisposable
    {
        private const int WM_HOTKEY = 0x0312;
        private const int WM_NCLBUTTONDOWN = 0x00A1;
        private const int HTCAPTION = 0x0002;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_NOREPEAT = 0x4000;
        private const int HOTKEY_SELECTION = 0xA701;
        private const int HOTKEY_OCR = 0xA702;
        private const int HOTKEY_ESCAPE = 0xA703;

        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_NOACTIVATE = 0x08000000L;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const int SM_SWAPBUTTON = 23;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        private readonly CosmicGate _host;
        private readonly WebView2 _webView;
        private readonly Action<string, object> _sendResponse;
        private readonly Action<string> _log;
        private HwndSource? _source;
        private IntPtr _hostHwnd;
        private bool _disposed;
        private bool _allowClose;
        private bool _popupVisible;
        private int _popupSequence;
        private int _flowSequence;
        private bool _ocrInProgress;
        private bool _selectionHotkeyRegistered;
        private bool _ocrHotkeyRegistered;
        private ViodCeraSelectionOverlay? _selectionOverlay;
        private Rectangle _popupBounds;
        private object? _popupPayload;
        private EventHandler? _popupDragFrame;
        // Physical primary-button state and cursor position (screen pixels); tests replace it.
        private Func<(bool Down, int X, int Y)> _pointerState = ReadPointerState;
        private WindowState _mainWindowState;
        private Rect _mainBounds;
        private bool _resizable;
        private bool _rememberBounds;
        private bool _boundsLoaded;
        private double _minWidth = 480;
        private double _minHeight = 340;
        private readonly string _windowStatePath;
        private readonly System.Windows.Threading.DispatcherTimer _boundsSaveTimer;

        private string _sourceLanguage = "en";
        private string _targetLanguage = "tr";
        private string _autoA = "en";
        private string _autoB = "tr";
        private bool _autoMode;
        private double _fontSize = 18;

        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(12)
        };

        public bool KeepWarm => true;
        public bool AllowClose => _allowClose;

        public ViodCeraBridge(CosmicGate host, WebView2 webView, Action<string, object> sendResponse, Action<string> log)
        {
            _host = host;
            _webView = webView;
            _sendResponse = sendResponse;
            _log = log;

            _windowStatePath = Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "KozmikData",
                "WindowState",
                "ViodCera.bounds.json");

            _boundsSaveTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            _boundsSaveTimer.Tick += (_, _) =>
            {
                _boundsSaveTimer.Stop();
                SaveWindowBounds();
            };

            _host.SourceInitialized += OnSourceInitialized;
            _host.Loaded += (_, _) => RememberMainBounds();
            _host.LocationChanged += (_, _) => ScheduleBoundsSave();
            _host.SizeChanged += (_, _) => ScheduleBoundsSave();

            if (new WindowInteropHelper(_host).Handle != IntPtr.Zero)
                AttachNativeHook();
        }

        public void ShowMainWindow()
        {
            RestoreMainWindowNoActivate();
            if (_disposed) return;
            _host.Activate();
            _host.Focus();
        }

        public void HideHost()
        {
            if (_disposed) return;
            RememberMainBoundsIfMain();
            UnregisterHotKey(_hostHwnd, HOTKEY_ESCAPE);
            try { _host.Hide(); } catch { }
        }

        public bool TryHandleApi(string op, string requestId, JsonElement payload)
        {
            switch (op)
            {
                case "viodcera.configure":
                    ApplyConfiguration(payload);
                    // Retry here so closing a conflicting app frees the shortcut without a restart.
                    RegisterGlobalHotkeys();
                    _sendResponse(requestId, new
                    {
                        ok = true,
                        popupGeometryVersion = 1,
                        popupDrag = true,
                        hotkeys = new { selection = _selectionHotkeyRegistered, ocr = _ocrHotkeyRegistered }
                    });
                    return true;

                case "viodcera.translate":
                    _ = HandleTranslateApiAsync(requestId, payload);
                    return true;

                case "viodcera.speech":
                    _ = HandleSpeechApiAsync(requestId, payload);
                    return true;

                case "viodcera.ocr.begin":
                    _sendResponse(requestId, new { ok = true, started = true });
                    _ = BeginOcrFlowAsync();
                    return true;

                case "viodcera.window.main":
                    if (_popupVisible && payload.ValueKind == JsonValueKind.Object &&
                        payload.TryGetProperty("onlyIfMain", out var onlyMain) && onlyMain.ValueKind == JsonValueKind.True)
                    {
                        if (_popupPayload != null) _ = EmitNativeEventAsync(_popupPayload);
                    }
                    else ShowMainWindow();
                    _sendResponse(requestId, new { ok = true });
                    return true;

                case "viodcera.window.hide":
                    // Geçici native akışlarda kullanılabilir; kullanıcıdaki ana × bunu çağırmaz.
                    HideHost();
                    _sendResponse(requestId, new { ok = true });
                    return true;

                case "viodcera.window.drag":
                    BeginWindowDrag();
                    _sendResponse(requestId, new { ok = true });
                    return true;

                case "viodcera.window.toggleMaximize":
                    ToggleMaximize();
                    _sendResponse(requestId, new { ok = true, maximized = _host.WindowState == WindowState.Maximized });
                    return true;

                case "viodcera.popup.close":
                    RestoreMainWindowNoActivate();
                    _sendResponse(requestId, new { ok = true });
                    return true;

                case "viodcera.popup.realign":
                    if (_popupVisible) ApplyPopupBounds(_popupBounds);
                    _sendResponse(requestId, new { ok = _popupVisible });
                    return true;

                case "viodcera.quit":
                    _allowClose = true;
                    _sendResponse(requestId, new { ok = true, closing = true });
                    _host.Dispatcher.BeginInvoke(new Action(() => _host.Close()));
                    return true;

                default:
                    return false;
            }
        }

        private void OnSourceInitialized(object? sender, EventArgs e) => AttachNativeHook();

        private void AttachNativeHook()
        {
            if (_source != null) return;
            _hostHwnd = new WindowInteropHelper(_host).Handle;
            if (_hostHwnd == IntPtr.Zero) return;

            _source = HwndSource.FromHwnd(_hostHwnd);
            _source?.AddHook(WndProc);
            RegisterGlobalHotkeys();
        }

        private void RegisterGlobalHotkeys()
        {
            if (_disposed || _hostHwnd == IntPtr.Zero) return;
            uint q = (uint)KeyInterop.VirtualKeyFromKey(Key.Q);
            // NOREPEAT: holding the keys must not start a burst of Ctrl+C injections.
            if (!_selectionHotkeyRegistered)
            {
                _selectionHotkeyRegistered = RegisterHotKey(_hostHwnd, HOTKEY_SELECTION, MOD_CONTROL | MOD_NOREPEAT, q);
                if (!_selectionHotkeyRegistered) _log("ViodCera: Ctrl+Q is registered by another application (" + Marshal.GetLastWin32Error() + ").");
            }
            if (!_ocrHotkeyRegistered)
            {
                _ocrHotkeyRegistered = RegisterHotKey(_hostHwnd, HOTKEY_OCR, MOD_ALT | MOD_NOREPEAT, q);
                if (!_ocrHotkeyRegistered) _log("ViodCera: Alt+Q is registered by another application (" + Marshal.GetLastWin32Error() + ").");
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_HOTKEY) return IntPtr.Zero;

            int id = wParam.ToInt32();
            if (id == HOTKEY_SELECTION)
            {
                handled = true;

                // Ctrl+Q her zaman yeni bir seçim çevirisi başlatır. Popup açıkken
                // ikinci Ctrl+Q artık "geri dön" değildir; kullanıcı yeni bir metin
                // seçtiyse aynı hotkey o metni yeniden yakalayıp çevirir. Popup'tan
                // çıkış yalnız Esc / × ile yapılır.

                // RegisterHotKey WM_HOTKEY mesajı Ctrl+Q hâlâ fiziksel olarak basılıyken
                // gelebilir. O anda Ctrl+C enjekte etmek bazı uygulamalarda kopyalamayı
                // yutuyordu. Aktif hedef pencereyi şimdi sakla; kopyayı tuşlar bırakılınca yap.
                IntPtr selectionTarget = GetForegroundWindow();
                _ = TranslateCurrentSelectionAsync(selectionTarget);
            }
            else if (id == HOTKEY_OCR)
            {
                handled = true;
                _ = BeginOcrFlowAsync();
            }
            else if (id == HOTKEY_ESCAPE && _popupVisible)
            {
                handled = true;
                RestoreMainWindowNoActivate();
            }

            return IntPtr.Zero;
        }

        private void ApplyConfiguration(JsonElement payload)
        {
            if (payload.ValueKind != JsonValueKind.Object) return;

            if (payload.TryGetProperty("sourceLanguage", out var s) && s.ValueKind == JsonValueKind.String)
                _sourceLanguage = NormalizeLanguageCode(s.GetString(), _sourceLanguage);
            if (payload.TryGetProperty("targetLanguage", out var t) && t.ValueKind == JsonValueKind.String)
                _targetLanguage = NormalizeLanguageCode(t.GetString(), _targetLanguage);
            if (payload.TryGetProperty("autoA", out var a) && a.ValueKind == JsonValueKind.String)
                _autoA = NormalizeLanguageCode(a.GetString(), _autoA);
            if (payload.TryGetProperty("autoB", out var b) && b.ValueKind == JsonValueKind.String)
                _autoB = NormalizeLanguageCode(b.GetString(), _autoB);
            if (payload.TryGetProperty("autoMode", out var m) && (m.ValueKind == JsonValueKind.True || m.ValueKind == JsonValueKind.False))
                _autoMode = m.GetBoolean();
            if (payload.TryGetProperty("fontSize", out var f) && f.TryGetDouble(out double fs))
                _fontSize = Math.Clamp(fs, 11, 48);

            if (payload.TryGetProperty("resizable", out var r) &&
                (r.ValueKind == JsonValueKind.True || r.ValueKind == JsonValueKind.False))
                _resizable = r.GetBoolean();

            if (payload.TryGetProperty("rememberBounds", out var rb) &&
                (rb.ValueKind == JsonValueKind.True || rb.ValueKind == JsonValueKind.False))
                _rememberBounds = rb.GetBoolean();

            if (payload.TryGetProperty("minWidth", out var mw) && mw.TryGetDouble(out double minW))
                _minWidth = Math.Clamp(minW, 320, 1600);

            if (payload.TryGetProperty("minHeight", out var mh) && mh.TryGetDouble(out double minH))
                _minHeight = Math.Clamp(minH, 240, 1200);

            ApplyWindowConfiguration();
        }

        private void ApplyWindowConfiguration()
        {
            if (_disposed) return;

            // WPF enforces these in WM_GETMINMAXINFO, even for SetWindowPos.
            // Main-window limits must never enlarge an OCR region or status popup.
            _host.MinWidth = _popupVisible ? 1 : _minWidth;
            _host.MinHeight = _popupVisible ? 1 : _minHeight;

            ApplyResizeChrome(_resizable && !_popupVisible);

            if (_rememberBounds && !_boundsLoaded)
            {
                _boundsLoaded = true;
                LoadWindowBounds();
            }
        }

        private void ApplyResizeChrome(bool enabled)
        {
            try
            {
                if (enabled)
                {
                    _host.ResizeMode = ResizeMode.CanResize;
                    System.Windows.Shell.WindowChrome.SetWindowChrome(
                        _host,
                        new System.Windows.Shell.WindowChrome
                        {
                            CaptionHeight = 0,
                            ResizeBorderThickness = new Thickness(7),
                            GlassFrameThickness = new Thickness(0),
                            CornerRadius = new CornerRadius(0),
                            UseAeroCaptionButtons = false
                        });
                }
                else
                {
                    _host.ResizeMode = ResizeMode.NoResize;
                    System.Windows.Shell.WindowChrome.SetWindowChrome(_host, null);
                }
            }
            catch (Exception ex)
            {
                _log("ViodCera resize chrome: " + ex.Message);
                _host.ResizeMode = enabled ? ResizeMode.CanResize : ResizeMode.NoResize;
            }
        }

        private void BeginWindowDrag()
        {
            if (_disposed) return;
            if (_hostHwnd == IntPtr.Zero)
                _hostHwnd = new WindowInteropHelper(_host).Handle;
            if (_hostHwnd == IntPtr.Zero) return;
            if (_popupVisible)
            {
                BeginPopupDrag();
                return;
            }

            if (_host.WindowState == WindowState.Maximized)
                _host.WindowState = WindowState.Normal;

            try
            {
                if (!_pointerState().Down) return;
                SetNoActivate(false);
                ReleaseCapture();
                GetCursorPos(out POINT cursor);
                var position = new IntPtr((cursor.Y << 16) | (cursor.X & 0xffff));
                SendMessage(_hostHwnd, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), position);
            }
            catch (Exception ex)
            {
                _log("ViodCera drag: " + ex.Message);
            }
            finally
            {
                if (_popupVisible) SetNoActivate(true);
            }
        }

        // The popup follows the pointer once per rendered frame until the button is released.
        // The system move loop (WM_NCLBUTTONDOWN) had to activate the popup, which took focus
        // from the game or video below and switched WebView2's memory mode, and it handled
        // every mouse message with a window move, so WebView2 content stuttered.
        private void BeginPopupDrag()
        {
            EndPopupDrag();
            var (down, startX, startY) = _pointerState();
            if (!down || !GetWindowRect(_hostHwnd, out RECT start)) return;
            int offsetX = startX - start.Left, offsetY = startY - start.Top;
            int lastLeft = start.Left, lastTop = start.Top;
            int sequence = _popupSequence;
            EventHandler? frame = null;
            frame = (_, _) =>
            {
                if (frame != _popupDragFrame) return;
                if (_disposed || !_popupVisible || sequence != _popupSequence) { EndPopupDrag(); return; }
                var (stillDown, x, y) = _pointerState();
                int left = x - offsetX, top = y - offsetY;
                if (left != lastLeft || top != lastTop)
                {
                    SetWindowPos(_hostHwnd, IntPtr.Zero, left, top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                    lastLeft = left;
                    lastTop = top;
                }
                if (!stillDown) EndPopupDrag();
            };
            _popupDragFrame = frame;
            CompositionTarget.Rendering += frame;
        }

        private void EndPopupDrag()
        {
            if (_popupDragFrame == null) return;
            CompositionTarget.Rendering -= _popupDragFrame;
            _popupDragFrame = null;
        }

        private static (bool Down, int X, int Y) ReadPointerState()
        {
            // GetAsyncKeyState reads physical buttons: with swapped buttons the primary one is VK_RBUTTON.
            int button = GetSystemMetrics(SM_SWAPBUTTON) != 0 ? 0x02 : 0x01;
            GetCursorPos(out POINT cursor);
            return ((GetAsyncKeyState(button) & 0x8000) != 0, cursor.X, cursor.Y);
        }

        private void ToggleMaximize()
        {
            if (_disposed || _popupVisible) return;
            RememberMainBoundsIfMain();
            _host.WindowState = _host.WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }

        private void ScheduleBoundsSave()
        {
            if (!_rememberBounds || _popupVisible || !_host.IsLoaded) return;
            if (_host.WindowState != WindowState.Normal) return;
            RememberMainBounds();
            _boundsSaveTimer.Stop();
            _boundsSaveTimer.Start();
        }

        private void SaveWindowBounds()
        {
            if (!_rememberBounds || _popupVisible || _host.WindowState != WindowState.Normal) return;
            try
            {
                RememberMainBounds();
                if (_mainBounds.Width <= 0 || _mainBounds.Height <= 0) return;
                string? dir = Path.GetDirectoryName(_windowStatePath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                string json = JsonSerializer.Serialize(new
                {
                    left = _mainBounds.Left,
                    top = _mainBounds.Top,
                    width = _mainBounds.Width,
                    height = _mainBounds.Height
                });
                File.WriteAllText(_windowStatePath, json, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                _log("ViodCera save bounds: " + ex.Message);
            }
        }

        private void LoadWindowBounds()
        {
            try
            {
                if (!File.Exists(_windowStatePath)) return;
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(_windowStatePath));
                JsonElement root = doc.RootElement;
                if (!TryReadDouble(root, "left", out double left) ||
                    !TryReadDouble(root, "top", out double top) ||
                    !TryReadDouble(root, "width", out double width) ||
                    !TryReadDouble(root, "height", out double height))
                    return;

                width = Math.Max(_minWidth, width);
                height = Math.Max(_minHeight, height);

                double vLeft = SystemParameters.VirtualScreenLeft;
                double vTop = SystemParameters.VirtualScreenTop;
                double vRight = vLeft + SystemParameters.VirtualScreenWidth;
                double vBottom = vTop + SystemParameters.VirtualScreenHeight;

                // At least a useful slice of the title area must remain reachable.
                bool visible = left < vRight - 80 && top < vBottom - 45 &&
                               left + width > vLeft + 80 && top + height > vTop + 45;
                if (!visible) return;

                _mainBounds = new Rect(left, top, width, height);
                _host.WindowStartupLocation = WindowStartupLocation.Manual;
                _host.Left = left;
                _host.Top = top;
                _host.Width = width;
                _host.Height = height;
            }
            catch (Exception ex)
            {
                _log("ViodCera load bounds: " + ex.Message);
            }
        }

        private static bool TryReadDouble(JsonElement root, string name, out double value)
        {
            value = 0;
            return root.ValueKind == JsonValueKind.Object &&
                   root.TryGetProperty(name, out JsonElement el) &&
                   el.TryGetDouble(out value);
        }

        private async Task HandleTranslateApiAsync(string requestId, JsonElement payload)
        {
            try
            {
                string text = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("text", out var textEl)
                    ? (textEl.GetString() ?? string.Empty)
                    : string.Empty;

                if (string.IsNullOrWhiteSpace(text))
                {
                    _sendResponse(requestId, new { ok = true, text = "", detectedSource = "", targetLanguage = _targetLanguage });
                    return;
                }

                TranslationResult result = await TranslateWithCurrentModeAsync(text).ConfigureAwait(true);
                _sendResponse(requestId, new
                {
                    ok = true,
                    text = result.Text,
                    detectedSource = result.DetectedSource,
                    targetLanguage = result.TargetLanguage
                });
            }
            catch (Exception ex)
            {
                _log("ViodCera translate API: " + ex);
                _sendResponse(requestId, new { ok = false, error = "translation_failed", message = ex.Message });
            }
        }

        private async Task TranslateCurrentSelectionAsync(IntPtr targetWindow)
        {
            if (_ocrInProgress) return;
            int flow = ++_flowSequence;
            try
            {
                string text = await CaptureSelectedTextAsync(targetWindow);
                if (_disposed || flow != _flowSequence) return;
                if (string.IsNullOrWhiteSpace(text))
                {
                    await ShowStatusPopupAsync("No text selected.");
                    return;
                }

                TranslationResult result = await TranslateWithCurrentModeAsync(text);
                if (_disposed || flow != _flowSequence) return;
                Rectangle bounds = GetSelectionPopupBounds();
                await ShowTranslationPopupAsync(bounds, text, result.Text, result.DetectedSource, result.TargetLanguage, "selection");
            }
            catch (Exception ex)
            {
                _log("ViodCera selection flow: " + ex);
                if (!_disposed && flow == _flowSequence) await ShowStatusPopupAsync("Translation could not be completed.");
            }
        }

        private async Task BeginOcrFlowAsync()
        {
            if (_ocrInProgress || _disposed) return;
            _ocrInProgress = true;
            int flow = ++_flowSequence;
            try
            {
                HideHost();
                var overlay = _selectionOverlay = new ViodCeraSelectionOverlay();
                Rectangle? selected = await overlay.SelectAsync();
                _selectionOverlay = null;
                if (_disposed || flow != _flowSequence) return;
                if (selected == null || selected.Value.Width < 2 || selected.Value.Height < 2)
                {
                    RestoreMainWindowNoActivate();
                    return;
                }

                Rectangle region = selected.Value;
                string text = await RecognizeRegionAsync(region);
                if (_disposed || flow != _flowSequence) return;
                if (string.IsNullOrWhiteSpace(text))
                {
                    await ShowTranslationPopupAsync(region, "", "No text detected in this area.", "", "", "ocr");
                    return;
                }

                TranslationResult result = await TranslateWithCurrentModeAsync(text);
                if (_disposed || flow != _flowSequence) return;
                await ShowTranslationPopupAsync(region, text, result.Text, result.DetectedSource, result.TargetLanguage, "ocr");
            }
            catch (Exception ex)
            {
                _log("ViodCera OCR flow: " + ex);
                if (!_disposed && flow == _flowSequence) await ShowStatusPopupAsync("OCR could not be completed.");
            }
            finally
            {
                _selectionOverlay = null;
                _ocrInProgress = false;
            }
        }

        private async Task<string> CaptureSelectedTextAsync(IntPtr targetWindow)
        {
            // WM_HOTKEY, Q/Ctrl key-up olaylarından önce gelebilir. Tarayıcılar ve bazı
            // oyun/uygulamalar Ctrl hâlâ basılıyken enjekte edilen Ctrl+C'yi güvenilir
            // biçimde işlemiyor. Önce hotkey'in fiziksel olarak bırakılmasını bekliyoruz.
            bool released = false;
            for (int i = 0; i < 100; i++)
            {
                bool ctrlDown = (GetAsyncKeyState(0x11) & 0x8000) != 0;
                bool qDown = (GetAsyncKeyState(0x51) & 0x8000) != 0;
                if (!ctrlDown && !qDown)
                {
                    released = true;
                    break;
                }
                await Task.Delay(15);
            }

            // Fiziksel Ctrl/Q hâlâ basılıysa sentetik Ctrl+C göndermek klavye durumunu
            // bozabilir ve hedef uygulamanın kopyayı yutmasına yol açabilir. Bu durumda
            // sessizce başarısız ol; kullanıcı tuşları bıraktığında tekrar Ctrl+Q yapabilir.
            if (!released)
                return string.Empty;

            // ViodCera hiçbir zaman foreground'u kendi üstüne almamalı. Hotkey sırasında
            // hedef pencere değişmişse seçimin bulunduğu pencereyi yeniden öne getir.
            if (targetWindow != IntPtr.Zero && GetForegroundWindow() != targetWindow)
            {
                try { SetForegroundWindow(targetWindow); } catch { }
                await Task.Delay(35);
            }

            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint before = GetClipboardSequenceNumber();
                if (!SendCtrlC())
                {
                    _log("ViodCera: SendInput rejected Ctrl+C (" + Marshal.GetLastWin32Error() + ").");
                    return string.Empty;
                }

                // Chromium/Office gibi uygulamalar clipboard'u asenkron güncelleyebilir.
                // Sabit 90 ms yerine gerçek clipboard değişimini bekle.
                for (int i = 0; i < 40; i++)
                {
                    await Task.Delay(20);
                    uint now = GetClipboardSequenceNumber();
                    if (now == before) continue;

                    try
                    {
                        if (System.Windows.Forms.Clipboard.ContainsText())
                        {
                            string captured = System.Windows.Forms.Clipboard.GetText();
                            if (!string.IsNullOrWhiteSpace(captured))
                                return captured.Trim();
                        }
                    }
                    catch
                    {
                        // Clipboard başka süreç tarafından kısa süreli kilitlenmiş olabilir.
                    }
                }

                // An unchanged clipboard means nothing was copied: never translate older
                // clipboard text as if it were the current selection.
                await Task.Delay(60);
            }

            return string.Empty;
        }

        private async Task<string> RecognizeRegionAsync(Rectangle region)
        {
            string tempPath = Path.Combine(Path.GetTempPath(), "viodcera_" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                using (var bmp = new Bitmap(region.Width, region.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(region.Left, region.Top, 0, 0, region.Size, CopyPixelOperation.SourceCopy);
                    bmp.Save(tempPath, ImageFormat.Png);
                }

                return await RecognizeImageFileAsync(tempPath);
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }

        private async Task<string> RecognizeImageFileAsync(string imagePath)
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(imagePath);
            using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
            BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
            using SoftwareBitmap softwareBitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

            var preferredCodes = _autoMode
                ? new[] { _autoA, _autoB }
                : new[] { _sourceLanguage };

            var candidates = new List<string>();
            foreach (string code in preferredCodes.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(code) || code == "auto") continue;
                try
                {
                    OcrEngine? engine = OcrEngine.TryCreateFromLanguage(new Language(ToBcp47(code)));
                    if (engine == null) continue;
                    OcrResult result = await engine.RecognizeAsync(softwareBitmap);
                    string text = ComposeOcrText(result);
                    if (!string.IsNullOrWhiteSpace(text)) candidates.Add(text);
                }
                catch { }
            }

            if (candidates.Count == 0)
            {
                OcrEngine? fallback = OcrEngine.TryCreateFromUserProfileLanguages();
                if (fallback != null)
                {
                    OcrResult result = await fallback.RecognizeAsync(softwareBitmap);
                    string text = ComposeOcrText(result);
                    if (!string.IsNullOrWhiteSpace(text)) candidates.Add(text);
                }
            }

            return candidates
                .OrderByDescending(ScoreOcrText)
                .FirstOrDefault() ?? string.Empty;
        }

        // OcrResult.Text puts every line of the region on a single line, so the
        // translation lost the layout of the original. Rebuild it from line geometry.
        private static string ComposeOcrText(OcrResult result)
        {
            var lines = new List<(string Text, double Top, double Bottom)>();
            foreach (OcrLine line in result.Lines)
            {
                if (line.Words.Count == 0) continue;
                lines.Add((line.Text,
                    line.Words.Min(word => word.BoundingRect.Y),
                    line.Words.Max(word => word.BoundingRect.Y + word.BoundingRect.Height)));
            }
            return ComposeOcrLines(lines);
        }

        // Lines of one paragraph are joined so the provider translates whole sentences and
        // the popup rewraps them at its own width. A blank-line gap, a list item or a jump
        // back up (another column) starts a new line, as in the original text.
        private static string ComposeOcrLines(IReadOnlyList<(string Text, double Top, double Bottom)> lines)
        {
            var kept = lines.Where(line => !string.IsNullOrWhiteSpace(line.Text)).ToList();
            if (kept.Count == 0) return string.Empty;
            double[] heights = kept.Select(line => line.Bottom - line.Top).OrderBy(height => height).ToArray();
            double lineHeight = Math.Max(1, heights[heights.Length / 2]);
            var gaps = new List<double>();
            for (int i = 1; i < kept.Count; i++) gaps.Add(kept[i].Top - kept[i - 1].Bottom);
            // Ordinary leading is the smallest gap; a paragraph gap is clearly larger.
            double smallestGap = gaps.Count > 1 ? Math.Max(0, gaps.Min()) : 0;
            double paragraphGap = Math.Max(lineHeight * 0.9, smallestGap * 1.6);

            var text = new StringBuilder(kept[0].Text.Trim());
            for (int i = 1; i < kept.Count; i++)
            {
                string next = kept[i].Text.Trim();
                double gap = gaps[i - 1];
                if (gap > paragraphGap || gap < -lineHeight * 0.5 || StartsListItem(next))
                    text.Append('\n');
                else if (text.Length > 1 && text[^1] == '-' && char.IsLetter(text[^2]) && char.IsLower(next[0]))
                    text.Length--; // A word hyphenated at the end of the line.
                else if (!(IsCjk(text[^1]) && IsCjk(next[0])))
                    text.Append(' ');
                text.Append(next);
            }
            return text.ToString();
        }

        private static bool StartsListItem(string line) =>
            System.Text.RegularExpressions.Regex.IsMatch(line, @"^(?:[•·▪◦‣*–—-]\s|\d{1,2}[.)]\s)");

        private static bool IsCjk(char c) =>
            (c >= '぀' && c <= 'ヿ') || (c >= '㐀' && c <= '鿿') || (c >= '豈' && c <= '﫿') || (c >= '＀' && c <= '￯');

        private async Task<TranslationResult> TranslateWithCurrentModeAsync(string text)
        {
            if (_autoMode)
            {
                TranslationResult first = await TranslateAsync(text, "auto", _autoB);
                if (LanguageMatches(first.DetectedSource, _autoB))
                    return await TranslateAsync(text, "auto", _autoA);
                return first;
            }

            return await TranslateAsync(text, _sourceLanguage, _targetLanguage);
        }

        private static async Task<TranslationResult> TranslateAsync(string text, string source, string target)
        {
            source = string.IsNullOrWhiteSpace(source) ? "auto" : source;
            target = string.IsNullOrWhiteSpace(target) ? "en" : target;

            // client/dt/sl/tl must stay in the query: v0.0.1 sent them in the body and
            // got 400/empty results. Only the text goes in the form body, because long
            // OCR or pasted text exceeds the provider's URL limit (HTTP 400 with GET).
            string url = "https://translate.googleapis.com/translate_a/single" +
                         "?client=gtx" +
                         "&dt=t" +
                         "&sl=" + Uri.EscapeDataString(source) +
                         "&tl=" + Uri.EscapeDataString(target);

            using HttpRequestMessage request = ProviderRequest(HttpMethod.Post, url);
            request.Content = new StringContent("q=" + Uri.EscapeDataString(text), Encoding.UTF8, "application/x-www-form-urlencoded");
            request.Headers.Accept.ParseAdd("application/json,text/plain,*/*");

            using HttpResponseMessage response = await Http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            string json = await response.Content.ReadAsStringAsync();

            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            var sb = new StringBuilder();

            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root[0].ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement segment in root[0].EnumerateArray())
                {
                    if (segment.ValueKind == JsonValueKind.Array && segment.GetArrayLength() > 0 && segment[0].ValueKind == JsonValueKind.String)
                        sb.Append(segment[0].GetString());
                }
            }

            if (sb.Length == 0)
                throw new InvalidOperationException("Translation provider returned an empty result.");

            string detected = "";
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 2 && root[2].ValueKind == JsonValueKind.String)
                detected = root[2].GetString() ?? "";

            return new TranslationResult(sb.ToString().Trim(), detected, target);
        }

        // HTTP/2: the provider answers HttpClient's default HTTP/1.1 requests with
        // 429 "unusual traffic" on every call, while it serves the same request over h2.
        // A new HttpRequestMessage is HTTP/1.1 whatever HttpClient.DefaultRequestVersion says.
        private static HttpRequestMessage ProviderRequest(HttpMethod method, string url)
        {
            var request = new HttpRequestMessage(method, url)
            {
                Version = System.Net.HttpVersion.Version20,
                VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
            };
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 ViodCera/0.0.5");
            return request;
        }

        // The provider reads at most this many characters (UTF-16) per request; more is HTTP 400.
        private const int SpeechTextLimit = 200;

        // Windows often has voices for its display language only (a Single Language edition
        // has one), and WebView2 then reads every language with that voice. Core fetches the
        // voice of the text's own language instead. The .alek sends the text in parts of at
        // most SpeechTextLimit characters, split at sentence ends.
        private async Task HandleSpeechApiAsync(string requestId, JsonElement payload)
        {
            try
            {
                string text = ReadString(payload, "text").Trim();
                string language = NormalizeLanguageCode(ReadString(payload, "language"), "auto");
                if (text.Length == 0 || text.Length > SpeechTextLimit || !IsLanguageCode(language))
                {
                    _sendResponse(requestId, new { ok = false, error = "invalid_speech_request" });
                    return;
                }

                // Text whose language is not known yet, such as source text before its translation.
                if (language == "auto")
                {
                    TranslationResult detected = await TranslateAsync(text, "auto", "en").ConfigureAwait(true);
                    language = NormalizeLanguageCode(detected.DetectedSource, "auto");
                    if (language == "auto" || !IsLanguageCode(language))
                        throw new InvalidOperationException("The provider did not detect the language to speak.");
                }

                byte[]? audio = await SynthesizeSpeechAsync(text, language).ConfigureAwait(true);
                if (audio == null)
                {
                    _sendResponse(requestId, new { ok = false, error = "speech_unsupported", language });
                    return;
                }
                _sendResponse(requestId, new { ok = true, audio = Convert.ToBase64String(audio), language });
            }
            catch (Exception ex)
            {
                _log("ViodCera speech API: " + ex.Message);
                _sendResponse(requestId, new { ok = false, error = "speech_failed" });
            }
        }

        // Returns null when the provider has no voice for the language.
        private static async Task<byte[]?> SynthesizeSpeechAsync(string text, string language)
        {
            string url = "https://translate.googleapis.com/translate_tts?ie=UTF-8&client=gtx" +
                         "&tl=" + Uri.EscapeDataString(ToProviderLanguage(language)) +
                         "&q=" + Uri.EscapeDataString(text);
            using HttpRequestMessage request = ProviderRequest(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("audio/mpeg,*/*");

            using HttpResponseMessage response = await Http.SendAsync(request);
            // The text is within the limit, so 400 means no voice for this language (e.g. fa).
            if (response.StatusCode == System.Net.HttpStatusCode.BadRequest) return null;
            response.EnsureSuccessStatusCode();
            byte[] audio = await response.Content.ReadAsByteArrayAsync();
            if (response.Content.Headers.ContentType?.MediaType != "audio/mpeg" || audio.Length == 0)
                throw new InvalidOperationException("Speech provider returned no audio.");
            return audio;
        }

        private static string ReadString(JsonElement payload, string name) =>
            payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;

        private static bool IsLanguageCode(string code) =>
            code == "auto" || System.Text.RegularExpressions.Regex.IsMatch(code, "^[a-z]{2,3}(-[a-z0-9]{2,4})?$");

        // The provider writes regions in upper case: zh-CN, zh-TW.
        private static string ToProviderLanguage(string code)
        {
            int dash = code.IndexOf('-');
            return dash < 0 ? code : code[..dash] + code[dash..].ToUpperInvariant();
        }

        private async Task ShowTranslationPopupAsync(Rectangle bounds, string sourceText, string translatedText, string detectedSource, string targetLanguage, string origin)
        {
            if (_disposed) return;

            RememberMainBoundsIfMain();
            if (!_popupVisible) _mainWindowState = _host.WindowState;
            _boundsSaveTimer.Stop();
            SetNoActivate(true);
            _popupVisible = true;
            _host.MinWidth = 1;
            _host.MinHeight = 1;
            _host.WindowState = WindowState.Normal;
            ApplyResizeChrome(false);
            int sequence = ++_popupSequence;
            _popupBounds = bounds;
            RegisterHotKey(_hostHwnd, HOTKEY_ESCAPE, 0, 0x1B);
            // Render the popup before revealing a hidden host: never flash the main UI
            // at the selected region, and never mix WPF DIPs with screen pixels.
            var popup = new
            {
                type = "popup",
                origin,
                sourceText,
                translatedText,
                detectedSource,
                targetLanguage,
                fontSize = _fontSize,
                popupId = sequence,
                bounds = new { x = bounds.X, y = bounds.Y, width = bounds.Width, height = bounds.Height }
            };
            _popupPayload = popup;
            await EmitNativeEventAsync(popup);
            if (_disposed || !_popupVisible || sequence != _popupSequence) return;
            if (_host.Visibility != Visibility.Visible) _host.Show();
            ApplyPopupBounds(bounds);
            // A move to a monitor with another DPI can schedule a WPF bounds update.
            await _host.Dispatcher.InvokeAsync(() =>
            {
                if (!_disposed && _popupVisible && sequence == _popupSequence) ApplyPopupBounds(bounds);
            }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        private void ApplyPopupBounds(Rectangle bounds)
        {
            _host.MinWidth = 1;
            _host.MinHeight = 1;
            if (_hostHwnd == IntPtr.Zero) _hostHwnd = new WindowInteropHelper(_host).Handle;
            SetWindowPos(_hostHwnd, HWND_TOPMOST, bounds.Left, bounds.Top,
                Math.Max(1, bounds.Width), Math.Max(1, bounds.Height), SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        private async Task ShowStatusPopupAsync(string message)
        {
            Rectangle bounds = GetPopupBoundsNearCursor(270, 74);
            await ShowTranslationPopupAsync(bounds, "", message, "", "", "status");

            // Durum uyarıları (ör. "No text selected") ana pencereyi compact
            // boyutta kilitlememeli. Kısa süre görünür, sonra otomatik olarak
            // ana pencere ölçülerine geri döner. Yeni bir popup açılmışsa eski
            // timer ona dokunmaz.
            int sequence = _popupSequence;
            await Task.Delay(1400);
            if (!_disposed && _popupVisible && sequence == _popupSequence)
                RestoreMainWindowNoActivate();
        }

        private Rectangle GetSelectionPopupBounds() => GetPopupBoundsNearCursor(420, 160);

        private Rectangle GetPopupBoundsNearCursor(int width, int height)
        {
            GetCursorPos(out POINT pt);
            var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
            Rectangle wa = screen.WorkingArea;
            width = Math.Min(width, wa.Width);
            height = Math.Min(height, wa.Height);
            int x = Math.Min(pt.X + 18, wa.Right - width);
            int y = Math.Min(pt.Y + 18, wa.Bottom - height);
            x = Math.Max(wa.Left, x);
            y = Math.Max(wa.Top, y);
            return new Rectangle(x, y, width, height);
        }

        private async Task EmitNativeEventAsync(object payload)
        {
            if (_webView.CoreWebView2 == null) return;
            string json = JsonSerializer.Serialize(payload).Replace("</script", "<\\/script", StringComparison.OrdinalIgnoreCase);
            try
            {
                await _webView.CoreWebView2.ExecuteScriptAsync($"window.__viodceraNativeEvent && window.__viodceraNativeEvent({json});");
            }
            catch (Exception ex)
            {
                _log("ViodCera event dispatch: " + ex.Message);
            }
        }

        private void RestoreMainWindowNoActivate()
        {
            if (_disposed) return;

            ++_flowSequence;
            _selectionOverlay?.Cancel();
            _popupSequence++;
            EndPopupDrag();
            UnregisterHotKey(_hostHwnd, HOTKEY_ESCAPE);
            SetNoActivate(false);
            ApplyResizeChrome(_resizable);

            if (_mainBounds.Width <= 0 || _mainBounds.Height <= 0)
                _mainBounds = new Rect(_host.Left, _host.Top, 560, 430);

            _host.WindowState = WindowState.Normal;
            _host.MinWidth = _minWidth;
            _host.MinHeight = _minHeight;
            _host.Left = _mainBounds.Left;
            _host.Top = _mainBounds.Top;
            _host.Width = _mainBounds.Width;
            _host.Height = _mainBounds.Height;

            if (_host.Visibility != Visibility.Visible)
            {
                bool activate = _host.ShowActivated;
                _host.ShowActivated = false;
                try { _host.Show(); }
                finally { _host.ShowActivated = activate; }
            }

            if (_hostHwnd == IntPtr.Zero)
                _hostHwnd = new WindowInteropHelper(_host).Handle;

            if (_mainWindowState == WindowState.Maximized) _host.WindowState = WindowState.Maximized;
            if (_hostHwnd != IntPtr.Zero)
            {
                SetWindowPos(
                    _hostHwnd,
                    HWND_NOTOPMOST,
                    0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
            _popupVisible = false;
            _popupPayload = null;
            _ = EmitNativeEventAsync(new { type = "main" });
        }

        private void RememberMainBounds()
        {
            if (_popupVisible) return;
            if (_host.WindowState != WindowState.Normal) return;
            _mainBounds = new Rect(_host.Left, _host.Top, _host.Width, _host.Height);
        }

        private void RememberMainBoundsIfMain()
        {
            if (!_popupVisible) RememberMainBounds();
        }

        private void SetNoActivate(bool enabled)
        {
            if (_hostHwnd == IntPtr.Zero)
                _hostHwnd = new WindowInteropHelper(_host).Handle;
            if (_hostHwnd == IntPtr.Zero) return;

            long style = GetWindowLongPtr(_hostHwnd, GWL_EXSTYLE).ToInt64();
            if (enabled) style |= WS_EX_NOACTIVATE;
            else style &= ~WS_EX_NOACTIVATE;
            SetWindowLongPtr(_hostHwnd, GWL_EXSTYLE, new IntPtr(style));
        }

        private static int ScoreOcrText(string text)
        {
            int letters = text.Count(char.IsLetterOrDigit);
            int printable = text.Count(c => !char.IsControl(c));
            return letters * 4 + printable;
        }

        private static bool LanguageMatches(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            string aa = a.Split('-')[0];
            string bb = b.Split('-')[0];
            return string.Equals(aa, bb, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeLanguageCode(string? value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            return value.Trim().ToLowerInvariant();
        }

        private static string ToBcp47(string code)
        {
            return code switch
            {
                "zh-cn" => "zh-Hans",
                "zh-tw" => "zh-Hant",
                _ => code
            };
        }

        // False when Windows rejected the input; a later attempt cannot succeed either.
        private static bool SendCtrlC()
        {
            INPUT[] inputs = new INPUT[4];
            inputs[0] = INPUT.Keyboard(0x11, 0);
            inputs[1] = INPUT.Keyboard(0x43, 0);
            inputs[2] = INPUT.Keyboard(0x43, 0x0002);
            inputs[3] = INPUT.Keyboard(0x11, 0x0002);
            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
        }

        public void Dispose()
        {
            if (_disposed) return;
            SaveWindowBounds();
            _boundsSaveTimer.Stop();
            _disposed = true;
            EndPopupDrag();
            ++_flowSequence;
            _selectionOverlay?.Cancel();
            _allowClose = true;

            try { _host.SourceInitialized -= OnSourceInitialized; } catch { }
            try { if (_source != null) _source.RemoveHook(WndProc); } catch { }
            try { if (_hostHwnd != IntPtr.Zero) UnregisterHotKey(_hostHwnd, HOTKEY_SELECTION); } catch { }
            try { if (_hostHwnd != IntPtr.Zero) UnregisterHotKey(_hostHwnd, HOTKEY_OCR); } catch { }
            try { if (_hostHwnd != IntPtr.Zero) UnregisterHotKey(_hostHwnd, HOTKEY_ESCAPE); } catch { }
            _source = null;
        }

        private readonly record struct TranslationResult(string Text, string DetectedSource, string TargetLanguage);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public INPUTUNION U;
            public static INPUT Keyboard(ushort vk, uint flags) => new INPUT
            {
                type = 1,
                U = new INPUTUNION { ki = new KEYBDINPUT { wVk = vk, dwFlags = flags } }
            };
        }

        // MOUSEINPUT is the largest member and sets the union's size. Without it INPUT is
        // 32 bytes on x64 instead of 40, and SendInput rejects every call (error 87): no
        // Ctrl+C reached any app, so Ctrl+Q always found the clipboard unchanged.
        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)] private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)] private static extern IntPtr GetWindowLong32(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)] private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)] private static extern IntPtr SetWindowLong32(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) => IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);
        private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value) => IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, value) : SetWindowLong32(hWnd, nIndex, value);

        private sealed class ViodCeraSelectionOverlay : Window
        {
            private const int WM_HOTKEY = 0x0312;
            private const int ID_SPACE = 0xB101;
            private const int ID_ENTER = 0xB102;
            private const int ID_ESCAPE = 0xB103;
            private const int GWL_EXSTYLE = -20;
            private const long WS_EX_NOACTIVATE = 0x08000000L;
            private const long WS_EX_TOOLWINDOW = 0x00000080L;
            private const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;
            private const uint SWP_NOACTIVATE = 0x0010;
            private const uint SWP_SHOWWINDOW = 0x0040;
            private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

            private readonly Canvas _canvas;
            private readonly System.Windows.Shapes.Rectangle _frame;
            private readonly TextBlock _hint;
            private readonly TextBlock[] _corners;
            private HwndSource? _source;
            private IntPtr _hwnd;
            private System.Windows.Point _start;
            private System.Windows.Point _current;
            private bool _down;
            private bool _dragged;
            private System.Drawing.Rectangle? _selectedPixels;
            private TaskCompletionSource<System.Drawing.Rectangle?>? _tcs;

            public ViodCeraSelectionOverlay()
            {
                WindowStyle = WindowStyle.None;
                AllowsTransparency = true;
                ResizeMode = ResizeMode.NoResize;
                ShowInTaskbar = false;
                ShowActivated = false;
                Topmost = true;
                Background = System.Windows.Media.Brushes.Transparent;
                Left = SystemParameters.VirtualScreenLeft;
                Top = SystemParameters.VirtualScreenTop;
                Width = SystemParameters.VirtualScreenWidth;
                Height = SystemParameters.VirtualScreenHeight;

                _canvas = new Canvas
                {
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(1, 0, 0, 0)),
                    Cursor = Cursors.Cross
                };

                _frame = new System.Windows.Shapes.Rectangle
                {
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(146, 188, 230)),
                    StrokeThickness = 1.4,
                    Fill = System.Windows.Media.Brushes.Transparent,
                    Visibility = Visibility.Collapsed,
                    IsHitTestVisible = false
                };
                _canvas.Children.Add(_frame);

                _hint = new TextBlock
                {
                    Text = "SPACE / ENTER  ◇  TRANSLATE    ESC / RIGHT-CLICK  ◇  CANCEL",
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(222, 231, 240)),
                    Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(228, 18, 23, 31)),
                    Padding = new Thickness(10, 5, 10, 5),
                    FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                    FontSize = 11,
                    Visibility = Visibility.Collapsed,
                    IsHitTestVisible = false
                };
                _canvas.Children.Add(_hint);

                _corners = Enumerable.Range(0, 4).Select(_ => new TextBlock
                {
                    Text = "◇",
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(165, 205, 240)),
                    FontSize = 15,
                    Visibility = Visibility.Collapsed,
                    IsHitTestVisible = false
                }).ToArray();
                foreach (var c in _corners) _canvas.Children.Add(c);

                Content = _canvas;
                _canvas.MouseLeftButtonDown += OnMouseDown;
                _canvas.MouseMove += OnMouseMove;
                _canvas.MouseLeftButtonUp += OnMouseUp;
                // Escape hatch for this full-screen overlay if another app owns the Esc hotkey.
                // Cancel on button-up so the click never reaches the window underneath.
                _canvas.MouseRightButtonUp += (_, e) => { e.Handled = true; Complete(null); };
                SourceInitialized += OnSourceInitialized;
                Loaded += (_, _) => FitVirtualScreen();
                Closed += (_, _) => { CleanupNative(); _tcs?.TrySetResult(null); _tcs = null; };
            }

            public Task<System.Drawing.Rectangle?> SelectAsync()
            {
                _tcs = new TaskCompletionSource<System.Drawing.Rectangle?>();
                Show();
                return _tcs.Task;
            }

            public void Cancel() => Complete(null);

            private void FitVirtualScreen()
            {
                var bounds = System.Windows.Forms.SystemInformation.VirtualScreen;
                SetWindowPos(_hwnd, HWND_TOPMOST, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                    SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }

            private void OnSourceInitialized(object? sender, EventArgs e)
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                _source = HwndSource.FromHwnd(_hwnd);
                _source?.AddHook(WndProc);

                long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
                ex |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex));
                try { SetWindowDisplayAffinity(_hwnd, WDA_EXCLUDEFROMCAPTURE); } catch { }

                RegisterHotKey(_hwnd, ID_SPACE, 0, 0x20);
                RegisterHotKey(_hwnd, ID_ENTER, 0, 0x0D);
                RegisterHotKey(_hwnd, ID_ESCAPE, 0, 0x1B);
                SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002 | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }

            private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                if (msg != WM_HOTKEY) return IntPtr.Zero;
                int id = wParam.ToInt32();
                if (id == ID_ESCAPE)
                {
                    handled = true;
                    Complete(null);
                }
                else if (id == ID_SPACE || id == ID_ENTER)
                {
                    handled = true;
                    Complete(_selectedPixels);
                }
                return IntPtr.Zero;
            }

            private void OnMouseDown(object sender, MouseButtonEventArgs e)
            {
                _selectedPixels = null;
                _down = true;
                _dragged = false;
                _start = e.GetPosition(_canvas);
                _current = _start;
                _canvas.CaptureMouse();
            }

            private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
            {
                if (!_down) return;
                _current = e.GetPosition(_canvas);
                if (Math.Abs(_current.X - _start.X) > 4 || Math.Abs(_current.Y - _start.Y) > 4)
                    _dragged = true;
                if (_dragged) UpdateSelectionFromDip(_start, _current);
            }

            private void OnMouseUp(object sender, MouseButtonEventArgs e)
            {
                if (!_down) return;
                _down = false;
                _canvas.ReleaseMouseCapture();
                _current = e.GetPosition(_canvas);

                if (_dragged)
                {
                    UpdateSelectionFromDip(_start, _current);
                }
                else
                {
                    System.Windows.Point screenDip = PointToScreen(_current);
                    var screenPoint = new System.Drawing.Point((int)Math.Round(screenDip.X), (int)Math.Round(screenDip.Y));
                    System.Drawing.Rectangle? winRect = FindUnderlyingWindowRect(screenPoint, _hwnd);
                    if (winRect != null) SetPixelSelection(winRect.Value);
                }
            }

            private void UpdateSelectionFromDip(System.Windows.Point a, System.Windows.Point b)
            {
                System.Windows.Point pa = PointToScreen(a);
                System.Windows.Point pb = PointToScreen(b);
                int left = (int)Math.Round(Math.Min(pa.X, pb.X));
                int top = (int)Math.Round(Math.Min(pa.Y, pb.Y));
                int right = (int)Math.Round(Math.Max(pa.X, pb.X));
                int bottom = (int)Math.Round(Math.Max(pa.Y, pb.Y));
                if (right - left < 2 || bottom - top < 2) return;
                SetPixelSelection(new System.Drawing.Rectangle(left, top, right - left, bottom - top));
            }

            private void SetPixelSelection(System.Drawing.Rectangle px)
            {
                _selectedPixels = px;

                System.Windows.Point tl = PointFromScreen(new System.Windows.Point(px.Left, px.Top));
                System.Windows.Point br = PointFromScreen(new System.Windows.Point(px.Right, px.Bottom));
                double left = Math.Min(tl.X, br.X);
                double top = Math.Min(tl.Y, br.Y);
                double width = Math.Max(1, Math.Abs(br.X - tl.X));
                double height = Math.Max(1, Math.Abs(br.Y - tl.Y));

                Canvas.SetLeft(_frame, left);
                Canvas.SetTop(_frame, top);
                _frame.Width = width;
                _frame.Height = height;
                _frame.Visibility = Visibility.Visible;

                var positions = new[]
                {
                    new System.Windows.Point(left - 7, top - 12),
                    new System.Windows.Point(left + width - 7, top - 12),
                    new System.Windows.Point(left - 7, top + height - 9),
                    new System.Windows.Point(left + width - 7, top + height - 9)
                };
                for (int i = 0; i < _corners.Length; i++)
                {
                    Canvas.SetLeft(_corners[i], positions[i].X);
                    Canvas.SetTop(_corners[i], positions[i].Y);
                    _corners[i].Visibility = Visibility.Visible;
                }

                _hint.Visibility = Visibility.Visible;
                _hint.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                double hintLeft = Math.Max(4, Math.Min(ActualWidth - _hint.DesiredSize.Width - 4, left + width - _hint.DesiredSize.Width));
                double hintTop = top + height + 8;
                if (hintTop + _hint.DesiredSize.Height > ActualHeight)
                    hintTop = Math.Max(4, top - _hint.DesiredSize.Height - 8);
                Canvas.SetLeft(_hint, hintLeft);
                Canvas.SetTop(_hint, hintTop);
            }

            private void Complete(System.Drawing.Rectangle? result)
            {
                if (_tcs == null) return;
                var tcs = _tcs;
                _tcs = null;
                CleanupNative();
                try { Close(); } catch { }
                tcs.TrySetResult(result);
            }

            private void CleanupNative()
            {
                try { if (_hwnd != IntPtr.Zero) UnregisterHotKey(_hwnd, ID_SPACE); } catch { }
                try { if (_hwnd != IntPtr.Zero) UnregisterHotKey(_hwnd, ID_ENTER); } catch { }
                try { if (_hwnd != IntPtr.Zero) UnregisterHotKey(_hwnd, ID_ESCAPE); } catch { }
                try { if (_source != null) _source.RemoveHook(WndProc); } catch { }
                _source = null;
            }

            private static System.Drawing.Rectangle? FindUnderlyingWindowRect(System.Drawing.Point point, IntPtr overlay)
            {
                System.Drawing.Rectangle? found = null;
                EnumWindows((hwnd, lParam) =>
                {
                    if (hwnd == overlay || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                    RECT r;
                    if (DwmGetWindowAttribute(hwnd, 9, out r, Marshal.SizeOf<RECT>()) != 0 && !GetWindowRect(hwnd, out r)) return true;
                    var rect = System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                    rect = System.Drawing.Rectangle.Intersect(rect, System.Windows.Forms.SystemInformation.VirtualScreen);
                    if (rect.Width < 20 || rect.Height < 20) return true;
                    if (!rect.Contains(point)) return true;
                    found = rect;
                    return false;
                }, IntPtr.Zero);
                return found;
            }

            [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
            private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

            [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
            [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
            [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
            [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
            [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
            [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
            [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
            [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
            [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
            [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)] private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);
            [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)] private static extern IntPtr GetWindowLong32(IntPtr hWnd, int nIndex);
            [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)] private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
            [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)] private static extern IntPtr SetWindowLong32(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
            private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) => IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);
            private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value) => IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, value) : SetWindowLong32(hWnd, nIndex, value);
        }
    }
}
