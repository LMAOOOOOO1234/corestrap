using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Bloxstrap.RobloxInterfaces
{
    /// <summary>
    /// Reads the BloxstrapRPC messages emitted by a Roblox experience.
    /// Game-triggered window control is disabled until the user enables it in Corestrap.
    /// </summary>
    public static class BloxstrapRpcReader
    {
        private const string MessagePrefix = "[BloxstrapRPC] ";
        private const int PollIntervalMs = 100;
        private const int MaxPendingCharacters = 65536;

        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private const uint SwpFrameChanged = 0x0020;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoSize = 0x0001;

        private const int GwlStyle = -16;
        private const int GwlExStyle = -20;
        private const long WsCaption = 0x00C00000L;
        private const long WsThickFrame = 0x00040000L;
        private const long WsExLayered = 0x00080000L;
        private const uint LwaColorKey = 0x00000001;
        private const uint LwaAlpha = 0x00000002;

        private static readonly object SyncRoot = new();
        private static CancellationTokenSource? _cancellation;
        private static bool _enabled;
        private static int _processId;

        private static NativeRect? _originalWindowRect;
        private static NativeRect? _lastWindowRect;
        private static IntPtr? _originalWindowStyle;

        private static byte _alpha = 255;
        private static bool _useAlpha;
        private static uint _colorKey;

        public static bool IsEnabled
        {
            get
            {
                lock (SyncRoot)
                    return _enabled;
            }
            set
            {
                lock (SyncRoot)
                    _enabled = value;
            }
        }

        public static void Start(string logFile, int processId)
        {
            if (string.IsNullOrWhiteSpace(logFile) || processId <= 0)
                return;

            CancellationTokenSource cancellation;

            lock (SyncRoot)
            {
                _cancellation?.Cancel();
                _cancellation?.Dispose();

                cancellation = new CancellationTokenSource();
                _cancellation = cancellation;
                _processId = processId;

                _originalWindowRect = null;
                _lastWindowRect = null;
                _originalWindowStyle = null;

                _alpha = 255;
                _useAlpha = false;
                _colorKey = 0;
            }

            _ = Task.Run(() => MonitorLogAsync(logFile, processId, cancellation.Token));
        }

        public static void Stop()
        {
            lock (SyncRoot)
            {
                _cancellation?.Cancel();
                _cancellation?.Dispose();
                _cancellation = null;
                _processId = 0;
            }
        }

        private static async Task MonitorLogAsync(string logFile, int processId, CancellationToken cancellationToken)
        {
            long position = 0;
            var pending = new StringBuilder();

            try
            {
                // This is the fresh log file captured for this launch. Read from the beginning
                // so commands printed immediately after Roblox starts are not missed.

                while (!cancellationToken.IsCancellationRequested)
                {
                    if (!IsProcessRunning(processId))
                        break;

                    try
                    {
                        using var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

                        if (stream.Length < position)
                        {
                            position = 0;
                            pending.Clear();
                        }

                        stream.Position = position;

                        using var reader = new StreamReader(stream, Encoding.UTF8, true, 4096, true);
                        string appendedText = await reader.ReadToEndAsync().ConfigureAwait(false);
                        position = stream.Position;

                        if (appendedText.Length > 0)
                        {
                            pending.Append(appendedText);

                            int newlineIndex;
                            while ((newlineIndex = IndexOfNewline(pending)) >= 0)
                            {
                                string line = pending.ToString(0, newlineIndex).TrimEnd('\r');
                                pending.Remove(0, newlineIndex + 1);
                                ProcessLogLine(line);
                            }

                            // A malformed or unexpectedly huge partial line must not grow memory forever.
                            if (pending.Length > MaxPendingCharacters)
                                pending.Clear();
                        }
                    }
                    catch (IOException)
                    {
                        // Roblox may be writing to the log at the same time. Retry on the next poll.
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        App.Logger.WriteLine("BloxstrapRpcReader", $"Could not read the Roblox log: {ex.Message}");
                        break;
                    }

                    await Task.Delay(PollIntervalMs, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("BloxstrapRpcReader", ex);
            }
        }

        private static int IndexOfNewline(StringBuilder value)
        {
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] == '\n')
                    return i;
            }

            return -1;
        }

        private static bool IsProcessRunning(int processId)
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
        }
        }

        private static void ProcessLogLine(string line)
        {
            int prefixIndex = line.IndexOf(MessagePrefix, StringComparison.Ordinal);
            if (prefixIndex < 0)
                return;

            string jsonPayload = line.Substring(prefixIndex + MessagePrefix.Length).Trim();
            if (jsonPayload.Length == 0)
                return;

            lock (SyncRoot)
            {
                if (!_enabled)
                    return;
            }

            try
            {
                using JsonDocument document = JsonDocument.Parse(jsonPayload);
                JsonElement root = document.RootElement;

                if (!root.TryGetProperty("command", out JsonElement commandElement) ||
                    commandElement.ValueKind != JsonValueKind.String)
                    return;

                string? command = commandElement.GetString();
                JsonElement data = root.TryGetProperty("data", out JsonElement dataElement)
                    ? dataElement.Clone()
                    : default;

                if (string.IsNullOrWhiteSpace(command))
                    return;

                Application.Current?.Dispatcher.BeginInvoke(new Action(() => ExecuteCommand(command, data)));
            }
            catch (JsonException)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "Ignored a malformed BloxstrapRPC message.");
            }
        }

        private static void ExecuteCommand(string command, JsonElement data)
        {
            IntPtr window = FindRobloxWindow(_processId);

            if (window == IntPtr.Zero)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"No top-level Roblox window was found for PID {_processId}; ignored '{command}'.");
                return;
            }

            CaptureOriginalWindow(window);

            switch (command)
            {
                case "StartWindow":
                    App.Logger.WriteLine("BloxstrapRpcReader", "Window control session started.");
                    break;

                case "StopWindow":
                    App.Logger.WriteLine("BloxstrapRpcReader", "Window control session stopped.");
                    break;

                case "SetWindow":
                    ApplyWindowData(window, data);
                    break;

                case "ResetWindow":
                    RestoreWindow(window);
                    break;

                case "SetWindowTitle":
                    string title = data.ValueKind == JsonValueKind.String
                        ? data.GetString() ?? "Roblox"
                        : "Roblox";
                    SetWindowText(window, title);
                    break;

                case "SetWindowTransparency":
                    ApplyTransparency(window, data);
                    break;

                case "SetWindowBorderless":
                    ApplyBorderless(window, data.ValueKind == JsonValueKind.True);
                    break;

                default:
                    // Other SDK commands are intentionally not executed by this first reader.
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Ignored unsupported command '{command}'.");
                    break;
            }
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        private static IntPtr FindRobloxWindow(int processId)
        {
            IntPtr result = IntPtr.Zero;

            EnumWindows((hWnd, _) =>
            {
                GetWindowThreadProcessId(hWnd, out uint windowProcessId);
                if (windowProcessId == (uint)processId && IsWindowVisible(hWnd))
                {
                    result = hWnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            return result;
        }

        private static void CaptureOriginalWindow(IntPtr window)
        {
            if (_originalWindowRect is not null || !GetWindowRect(window, out NativeRect rect))
                return;

            _originalWindowRect = rect;
            _lastWindowRect = rect;
            _originalWindowStyle = GetWindowLongPtr(window, GwlStyle);
        }

        private static void ApplyWindowData(IntPtr window, JsonElement data)
        {
            if (data.ValueKind != JsonValueKind.Object || !GetWindowRect(window, out NativeRect current))
                return;

            NativeRect target = _lastWindowRect ?? current;

            if (TryGetInt(data, "x", out int x))
                target.Left = x;

            if (TryGetInt(data, "y", out int y))
                target.Top = y;

            int width = target.Right - target.Left;
            int height = target.Bottom - target.Top;

            if (TryGetInt(data, "width", out int newWidth))
                width = Math.Clamp(newWidth, 320, 7680);

            if (TryGetInt(data, "height", out int newHeight))
                height = Math.Clamp(newHeight, 240, 4320);

            target.Right = target.Left + width;
            target.Bottom = target.Top + height;

            if (SetWindowPos(window, IntPtr.Zero, target.Left, target.Top, width, height,
                SwpNoZOrder | SwpNoActivate | SwpShowWindow))
            {
                _lastWindowRect = target;
                App.Logger.WriteLine("BloxstrapRpcReader", $"Applied SetWindow: {width}x{height} at ({target.Left}, {target.Top}).");
            }
            else
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"SetWindow failed with Win32 error {Marshal.GetLastWin32Error()}.");
            }
        }

        private static void RestoreWindow(IntPtr window)
        {
            if (_originalWindowRect is not NativeRect original)
                return;

            int width = original.Right - original.Left;
            int height = original.Bottom - original.Top;

            if (SetWindowPos(window, IntPtr.Zero, original.Left, original.Top, width, height,
                SwpNoZOrder | SwpNoActivate | SwpShowWindow))
                _lastWindowRect = original;
        }

        private static void ApplyTransparency(IntPtr window, JsonElement data)
        {
            if (data.ValueKind != JsonValueKind.Object)
                return;

            if (data.TryGetProperty("transparency", out JsonElement transparency) &&
                transparency.ValueKind == JsonValueKind.Number &&
                transparency.TryGetDouble(out double opacity))
                _alpha = (byte)Math.Clamp((int)Math.Round(Math.Clamp(opacity, 0d, 1d) * 255d), 0, 255);

            if (data.TryGetProperty("useAlpha", out JsonElement useAlpha) &&
                (useAlpha.ValueKind == JsonValueKind.True || useAlpha.ValueKind == JsonValueKind.False))
                _useAlpha = useAlpha.GetBoolean();

            if (data.TryGetProperty("color", out JsonElement color) && color.ValueKind == JsonValueKind.String)
            {
                string? colorText = color.GetString();

                if (!string.IsNullOrWhiteSpace(colorText))
                {
                    string hex = colorText.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                        ? colorText.Substring(2)
                        : colorText.TrimStart('#');

                    if (uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint parsed))
                        _colorKey = parsed;
                }
            }

            long extendedStyle = GetWindowLongPtr(window, GwlExStyle).ToInt64();
            SetWindowLongPtr(window, GwlExStyle, new IntPtr(extendedStyle | WsExLayered));

            if (_useAlpha)
                SetLayeredWindowAttributes(window, 0, _alpha, LwaAlpha);
            else
                SetLayeredWindowAttributes(window, _colorKey, 255, LwaColorKey);
        }

        private static void ApplyBorderless(IntPtr window, bool borderless)
        {
            if (_originalWindowStyle is not IntPtr originalStyle)
                return;

            long style = originalStyle.ToInt64();

            if (borderless)
                style &= ~(WsCaption | WsThickFrame);

            SetWindowLongPtr(window, GwlStyle, new IntPtr(style));
            SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0,
                SwpNoZOrder | SwpNoActivate | SwpNoMove | SwpNoSize | SwpFrameChanged);
        }

        private static bool TryGetInt(JsonElement data, string name, out int value)
        {
            value = 0;

            return data.TryGetProperty(name, out JsonElement element) &&
                element.ValueKind == JsonValueKind.Number &&
                element.TryGetInt32(out value);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetWindowText(IntPtr hWnd, string text);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetLayeredWindowAttributes(IntPtr hWnd, uint colorKey, byte alpha, uint flags);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
        private static extern int GetWindowLong32(IntPtr hWnd, int index);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr GetWindowLong64(IntPtr hWnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        private static extern int SetWindowLong32(IntPtr hWnd, int index, int value);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr SetWindowLong64(IntPtr hWnd, int index, IntPtr value);

        private static IntPtr GetWindowLongPtr(IntPtr hWnd, int index)
        {
            return IntPtr.Size == 8
                ? GetWindowLong64(hWnd, index)
                : new IntPtr(GetWindowLong32(hWnd, index));
        }

        private static IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value)
        {
            return IntPtr.Size == 8
                ? SetWindowLong64(hWnd, index, value)
                : new IntPtr(SetWindowLong32(hWnd, index, value.ToInt32()));
        }
    }
}
