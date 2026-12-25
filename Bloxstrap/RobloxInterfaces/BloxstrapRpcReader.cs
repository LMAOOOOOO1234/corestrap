using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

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
        private static bool _desktopActionsEnabled;
        private static DateTime _lastDesktopActionUtc = DateTime.MinValue;
        private static DateTime _lastCustomActionUtc = DateTime.MinValue;
        private static int _processId;

        private static NativeRect? _originalWindowRect;
        private static NativeRect? _lastWindowRect;
        private static IntPtr? _originalWindowStyle;
        private static IntPtr? _originalWindowExtendedStyle;
        private static string? _originalWindowTitle;
        private static IntPtr _originalLargeIcon = IntPtr.Zero;
        private static IntPtr _originalSmallIcon = IntPtr.Zero;

        private static byte _alpha = 255;
        private static bool _useAlpha;
        private static uint _colorKey;
        private static DispatcherTimer? _shakeTimer;
        private static NativeRect? _shakeBaseRect;
        private static IntPtr _shakeWindow = IntPtr.Zero;
        private static IntPtr _customWindowIcon = IntPtr.Zero;
        private static CancellationTokenSource? _actionSequenceCancellation;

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

        public static bool IsDesktopActionsEnabled
        {
            get
            {
                lock (SyncRoot)
                    return _desktopActionsEnabled;
            }
            set
            {
                lock (SyncRoot)
                    _desktopActionsEnabled = value;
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
                _originalWindowExtendedStyle = null;
                _originalWindowTitle = null;
                _originalLargeIcon = IntPtr.Zero;
                _originalSmallIcon = IntPtr.Zero;
                _shakeTimer?.Stop();
                _shakeTimer = null;
                _shakeBaseRect = null;
                _shakeWindow = IntPtr.Zero;
                if (_customWindowIcon != IntPtr.Zero)
                {
                    DestroyIcon(_customWindowIcon);
                    _customWindowIcon = IntPtr.Zero;
                }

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
                if (!_enabled && !_desktopActionsEnabled)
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
            if (String.Equals(command, "RunCustomAction", StringComparison.Ordinal))
            {
                if (!IsDesktopActionsEnabled)
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", "Ignored RunCustomAction because desktop actions are disabled.");
                    return;
                }

                ExecuteCustomAction(data);
                return;
            }

            if (IsDesktopActionCommand(command))
            {
                if (!IsDesktopActionsEnabled)
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Ignored desktop action '{command}' because desktop actions are disabled.");
                    return;
                }

                ExecuteDesktopAction(command, data);
                return;
            }

            if (!IsEnabled)
                return;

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

                case "EditRobloxWindow":
                    EditRobloxWindow(window, data);
                    break;

                default:
                    // Other SDK commands are intentionally not executed by this first reader.
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Ignored unsupported command '{command}'.");
                    break;
            }
        }


        private static void ExecuteCustomAction(JsonElement data)
        {
            if (!TryGetString(data, "id", out string actionId))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "RunCustomAction requires a string 'id' value.");
                return;
            }

            lock (SyncRoot)
            {
                if (DateTime.UtcNow - _lastCustomActionUtc < TimeSpan.FromMilliseconds(250))
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Rate-limited custom action '{actionId}'.");
                    return;
                }

                _lastCustomActionUtc = DateTime.UtcNow;
            }

            if (!CustomActionManager.TryResolveAction(actionId, out string actionCommand, out JsonElement actionData))
                return;

            App.Logger.WriteLine("BloxstrapRpcReader", $"Running custom action '{actionId}' using '{actionCommand}'.");
            if (String.Equals(actionCommand, "RunActionSequence", StringComparison.Ordinal))
                ExecuteDesktopAction(actionCommand, actionData);
            else
                ExecuteCommand(actionCommand, actionData);
        }

        private static bool IsDesktopActionCommand(string command)
        {
            return command is "OpenNotepad"
                or "OpenCalculator"
                or "OpenOutputFolder"
                or "OpenApp"
                or "CreateTextFile"
                or "CreatePngFile"
                or "SetWallpaper"
                or "StopAnimatedWallpaper"
                or "DownloadWallpaper"
                or "DownloadAndOpenImage"
                or "DownloadAndOpenVideo"
                or "DownloadAndOpenText"
                or "DownloadAndOpenAudio"
                or "DownloadInstaller"
                or "DownloadAsset"
                or "PlayAudio"
                or "PlayVoiceLine"
                or "PlayRandomSound"
                or "StopAudio"
                or "SetVolume"
                or "AudioFade"
                or "ShowOverlay"
                or "ShowFakeCrashScreen"
                or "ShowErrorDialog"
                or "ShowNotification"
                or "TypeText"
                or "ShowImage"
                or "PlayVideo"
                or "PauseVideo"
                or "ResumeVideo"
                or "SetVideoVolume"
                or "StopVideo"
                or "GenerateDeadImage"
                or "CancelActionSequence"
                or "RestoreEffects";
        }

        private static void ExecuteDesktopAction(string command, JsonElement data, bool bypassRateLimit = false)
        {
            if (!bypassRateLimit)
            {
                lock (SyncRoot)
                {
                    if (DateTime.UtcNow - _lastDesktopActionUtc < TimeSpan.FromMilliseconds(750))
                    {
                        App.Logger.WriteLine("BloxstrapRpcReader", $"Rate-limited desktop action '{command}'.");
                        return;
                    }

                    _lastDesktopActionUtc = DateTime.UtcNow;
                }
            }

            try
            {
                switch (command)
                {
                    case "OpenNotepad":
                        Process.Start(new ProcessStartInfo { FileName = "notepad.exe", UseShellExecute = true });
                        App.Logger.WriteLine("BloxstrapRpcReader", "Opened Notepad from a game request.");
                        break;

                    case "OpenCalculator":
                        Process.Start(new ProcessStartInfo { FileName = "calc.exe", UseShellExecute = true });
                        App.Logger.WriteLine("BloxstrapRpcReader", "Opened Calculator from a game request.");
                        break;

                    case "OpenOutputFolder":
                        DesktopAssetManager.EnsureCatalogExists();
                        string outputDirectory = GetDesktopActionsDirectory();
                        Directory.CreateDirectory(outputDirectory);
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "explorer.exe",
                            Arguments = "\"" + outputDirectory + "\"",
                            UseShellExecute = true
                        });
                        App.Logger.WriteLine("BloxstrapRpcReader", "Opened the Corestrap DesktopActions folder.");
                        break;

                    case "OpenApp":
                        DesktopAppManager.OpenApp(data);
                        break;

                    case "CreateTextFile":
                        CreateTextFileFromRequest(data);
                        break;

                    case "CreatePngFile":
                        CreatePngFileFromRequest(data);
                        break;

                    case "SetWallpaper":
                        SetWallpaperFromRequest(data);
                        break;

                    case "StopAnimatedWallpaper":
                        AnimatedWallpaperManager.Stop();
                        App.Logger.WriteLine("BloxstrapRpcReader", "Stopped the animated desktop wallpaper.");
                        break;

                    case "PlayAudio":
                        DesktopAudioManager.Play(data);
                        break;

                    case "PlayVoiceLine":
                        DesktopAudioManager.PlayVoiceLine(data);
                        break;

                    case "PlayRandomSound":
                        DesktopAudioManager.PlayRandom(data);
                        break;

                    case "StopAudio":
                        DesktopAudioManager.Stop(data);
                        break;

                    case "SetVolume":
                        DesktopAudioManager.SetVolume(data);
                        break;

                    case "AudioFade":
                        DesktopAudioManager.Fade(data);
                        break;

                    case "ShowOverlay":
                        HorrorEffectManager.ShowOverlay(data);
                        break;

                    case "ShowFakeCrashScreen":
                        HorrorEffectManager.ShowFakeCrashScreen(data);
                        break;

                    case "ShowErrorDialog":
                        HorrorEffectManager.ShowErrorDialog(data);
                        break;

                    case "ShowNotification":
                        HorrorEffectManager.ShowNotification(data);
                        break;

                    case "TypeText":
                        HorrorEffectManager.TypeText(data);
                        break;

                    case "ShowImage":
                        HorrorEffectManager.ShowImage(data);
                        break;

                    case "PlayVideo":
                        HorrorEffectManager.PlayVideo(data);
                        break;

                    case "PauseVideo":
                        HorrorEffectManager.PauseVideo();
                        break;

                    case "ResumeVideo":
                        HorrorEffectManager.ResumeVideo();
                        break;

                    case "SetVideoVolume":
                        HorrorEffectManager.SetVideoVolume(data);
                        break;

                    case "StopVideo":
                        HorrorEffectManager.StopVideo();
                        break;

                    case "GenerateDeadImage":
                        _ = HorrorEffectManager.GenerateDeadAvatarImageAsync(data);
                        break;

                    case "RunActionSequence":
                        StartActionSequence(data);
                        break;

                    case "CancelActionSequence":
                        CancelActionSequence();
                        break;

                    case "RestoreEffects":
                        CancelActionSequence();
                        HorrorEffectManager.CloseAll();
                        DesktopAudioManager.StopAll();
                        AnimatedWallpaperManager.Stop();
                        IntPtr restoreWindow = FindRobloxWindow(_processId);
                        if (restoreWindow != IntPtr.Zero)
                            RestoreWindow(restoreWindow);
                        App.Logger.WriteLine("BloxstrapRpcReader", "Restored Corestrap-managed windows, audio, wallpaper animation and Roblox window effects.");
                        break;

                    case "DownloadWallpaper":
                    case "DownloadAndOpenImage":
                    case "DownloadAndOpenVideo":
                    case "DownloadAndOpenText":
                    case "DownloadAndOpenAudio":
                    case "DownloadInstaller":
                    case "DownloadAsset":
                        _ = DesktopAssetManager.HandleRequestAsync(command, data);
                        break;
                }
            }
            catch (Exception ex) when (ex is IOException
                || ex is UnauthorizedAccessException
                || ex is InvalidOperationException
                || ex is System.ComponentModel.Win32Exception
                || ex is ArgumentException)
            {
                App.Logger.WriteException("BloxstrapRpcReader", ex);
            }
        }

        private static void StartActionSequence(JsonElement steps)
        {
            if (steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() == 0 || steps.GetArrayLength() > 24)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "RunActionSequence requires an array containing 1 to 24 locally defined steps.");
                return;
            }

            CancelActionSequence();

            var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            _actionSequenceCancellation = cancellation;
            JsonElement safeSteps = steps.Clone();

            _ = RunActionSequenceAsync(safeSteps, cancellation);
        }

        private static async Task RunActionSequenceAsync(JsonElement steps, CancellationTokenSource cancellation)
        {
            try
            {
                foreach (JsonElement step in steps.EnumerateArray())
                {
                    cancellation.Token.ThrowIfCancellationRequested();

                    if (step.ValueKind != JsonValueKind.Object ||
                        !TryGetString(step, "command", out string command) ||
                        !CustomActionManager.IsSequenceCommandAllowed(command))
                    {
                        App.Logger.WriteLine("BloxstrapRpcReader", "Stopped an action sequence because a step used an invalid or unsupported command.");
                        break;
                    }

                    int delayMs = TryGetInt(step, "delayMs", out int requestedDelay)
                        ? Math.Clamp(requestedDelay, 0, 10000)
                        : 0;

                    if (delayMs > 0)
                        await Task.Delay(delayMs, cancellation.Token).ConfigureAwait(false);

                    JsonElement stepData;
                    if (step.TryGetProperty("data", out JsonElement suppliedData) &&
                        suppliedData.ValueKind == JsonValueKind.Object)
                    {
                        stepData = suppliedData.Clone();
                    }
                    else
                    {
                        using JsonDocument emptyData = JsonDocument.Parse("{}");
                        stepData = emptyData.RootElement.Clone();
                    }

                    if (Application.Current is null)
                        break;

                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        if (IsDesktopActionsEnabled)
                            ExecuteDesktopAction(command, stepData, true);
                    });
                }
            }
            catch (OperationCanceledException)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "Action sequence was cancelled or reached its maximum run time.");
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("BloxstrapRpcReader", ex);
            }
            finally
            {
                if (ReferenceEquals(_actionSequenceCancellation, cancellation))
                    _actionSequenceCancellation = null;

                cancellation.Dispose();
            }
        }

        private static void CancelActionSequence()
        {
            CancellationTokenSource? cancellation = _actionSequenceCancellation;
            _actionSequenceCancellation = null;

            if (cancellation is not null)
            {
                try
                {
                    cancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        private static string GetDesktopActionsDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Corestrap",
                "DesktopActions");
        }

        private static bool TryGetString(JsonElement data, string propertyName, out string value)
        {
            value = String.Empty;

            return data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty(propertyName, out JsonElement element)
                && element.ValueKind == JsonValueKind.String
                && (value = element.GetString() ?? String.Empty).Length > 0;
        }

        private static string? GetSafeOutputPath(string requestedName, string extension)
        {
            string fileName = requestedName.Trim();

            if (fileName.Length == 0)
                return null;

            if (!fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                fileName += extension;

            if (!String.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
                return null;

            string baseName = Path.GetFileNameWithoutExtension(fileName);

            if (String.IsNullOrWhiteSpace(baseName)
                || baseName.Length > 64
                || baseName == "."
                || baseName == ".."
                || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || baseName.Any(ch => !(Char.IsLetterOrDigit(ch) || ch == ' ' || ch == '-' || ch == '_' || ch == '.')))
                return null;

            string root = Path.GetFullPath(GetDesktopActionsDirectory());
            string destination = Path.GetFullPath(Path.Combine(root, fileName));
            string expectedPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;

            if (!destination.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
                return null;

            return destination;
        }

        private static bool ConfirmDesktopAction(string message)
        {
            return Frontend.ShowMessageBox(
                message,
                MessageBoxImage.Warning,
                MessageBoxButton.YesNo) == MessageBoxResult.Yes;
        }

        private static void CreateTextFileFromRequest(JsonElement data)
        {
            if (!TryGetString(data, "name", out string requestedName)
                || !TryGetString(data, "content", out string fileContent))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "CreateTextFile requires string 'name' and 'content' values.");
                return;
            }

            if (fileContent.Length > 32768)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "CreateTextFile rejected: content exceeds 32,768 characters.");
                return;
            }

            string? destination = GetSafeOutputPath(requestedName, ".txt");

            if (destination is null)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "CreateTextFile rejected an invalid file name.");
                return;
            }

            string fileName = Path.GetFileName(destination);
            if (!ConfirmDesktopAction(
                $"A Roblox experience requested to create '{fileName}' with text content in:\n\n{GetDesktopActionsDirectory()}\n\nExisting files will not be overwritten. Allow this?"))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"User declined CreateTextFile for '{fileName}'.");
                return;
            }

            Directory.CreateDirectory(GetDesktopActionsDirectory());

            using (var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(stream, Encoding.UTF8))
                writer.Write(fileContent);

            Process.Start(new ProcessStartInfo
            {
                FileName = destination,
                UseShellExecute = true
            });

            App.Logger.WriteLine("BloxstrapRpcReader", $"Created and opened text file '{fileName}'.");
        }

        private static void CreatePngFileFromRequest(JsonElement data)
        {
            if (!TryGetString(data, "name", out string requestedName))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "CreatePngFile requires a string 'name' value.");
                return;
            }

            int width = TryGetInt(data, "width", out int requestedWidth) ? requestedWidth : 512;
            int height = TryGetInt(data, "height", out int requestedHeight) ? requestedHeight : 512;

            if (width < 1 || height < 1 || width > 1024 || height > 1024 || (long)width * height > 1048576)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "CreatePngFile rejected: dimensions must be between 1 and 1024 pixels per side.");
                return;
            }

            string colorText = TryGetString(data, "color", out string requestedColor)
                ? requestedColor.Trim().TrimStart('#')
                : "3366FF";

            if (colorText.Length != 6
                || !UInt32.TryParse(colorText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "CreatePngFile rejected: color must be a six-digit RGB hex value.");
                return;
            }

            string? destination = GetSafeOutputPath(requestedName, ".png");

            if (destination is null)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "CreatePngFile rejected an invalid file name.");
                return;
            }

            string fileName = Path.GetFileName(destination);
            if (!ConfirmDesktopAction(
                $"A Roblox experience requested to create a {width} x {height} PNG named '{fileName}' in:\n\n{GetDesktopActionsDirectory()}\n\nThe image will be a solid color. Existing files will not be overwritten. Allow this?"))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"User declined CreatePngFile for '{fileName}'.");
                return;
            }

            Directory.CreateDirectory(GetDesktopActionsDirectory());

            int stride = checked(width * 4);
            byte[] pixels = new byte[checked(stride * height)];
            byte red = (byte)((rgb >> 16) & 0xFF);
            byte green = (byte)((rgb >> 8) & 0xFF);
            byte blue = (byte)(rgb & 0xFF);

            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = blue;
                pixels[i + 1] = green;
                pixels[i + 2] = red;
                pixels[i + 3] = 255;
            }

            var bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, stride, 0);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using (var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                encoder.Save(stream);

            Process.Start(new ProcessStartInfo
            {
                FileName = destination,
                UseShellExecute = true
            });

            App.Logger.WriteLine("BloxstrapRpcReader", $"Created and opened {width}x{height} PNG file '{fileName}'.");
        }

        private static void SetWallpaperFromRequest(JsonElement data)
        {
            if (!TryGetString(data, "name", out string requestedName))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "SetWallpaper requires a string 'name' value.");
                return;
            }

            string extension = String.Equals(Path.GetExtension(requestedName), ".gif", StringComparison.OrdinalIgnoreCase)
                ? ".gif"
                : ".png";
            string? imagePath = GetSafeOutputPath(requestedName, extension);

            bool validImage = imagePath is not null &&
                File.Exists(imagePath) &&
                (extension == ".gif" ? IsGifFile(imagePath) : IsPngFile(imagePath));

            if (!validImage)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "SetWallpaper rejected: the requested PNG or GIF was not found or was invalid in the Corestrap DesktopActions folder.");
                return;
            }

            string fileName = Path.GetFileName(imagePath!);
            if (!ConfirmDesktopAction(
                $"A Roblox experience requested to set your Windows desktop wallpaper to '{fileName}'.\n\nThe file is located in:\n{GetDesktopActionsDirectory()}\n\nAllow this change?"))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"User declined SetWallpaper for '{fileName}'.");
                return;
            }

            if (extension == ".gif")
            {
                AnimatedWallpaperManager.SetAnimatedWallpaper(imagePath!);
                App.Logger.WriteLine("BloxstrapRpcReader", $"Set animated desktop wallpaper to '{fileName}'.");
            }
            else
            {
                AnimatedWallpaperManager.Stop();
                if (SystemParametersInfo(20, 0, imagePath!, 0x01 | 0x02))
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Set desktop wallpaper to '{fileName}'.");
                else
                    App.Logger.WriteLine("BloxstrapRpcReader", $"SetWallpaper failed with Win32 error {Marshal.GetLastWin32Error()}.");
            }
        }

        private static bool IsGifFile(string path)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length < 6)
                    return false;

                byte[] signature = new byte[6];
                if (stream.Read(signature, 0, signature.Length) != signature.Length)
                    return false;

                string header = Encoding.ASCII.GetString(signature);
                return header == "GIF87a" || header == "GIF89a";
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static bool IsPngFile(string path)
        {
            byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 };

            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length < signature.Length)
                    return false;

                for (int i = 0; i < signature.Length; i++)
                {
                    if (stream.ReadByte() != signature[i])
                        return false;
                }

                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfo(uint action, uint param, string value, uint winIniFlags);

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
            _originalWindowExtendedStyle = GetWindowLongPtr(window, GwlExStyle);
            _originalWindowTitle = GetWindowTitle(window);
            _originalLargeIcon = SendMessage(window, 0x007F, new IntPtr(1), IntPtr.Zero);
            _originalSmallIcon = SendMessage(window, 0x007F, IntPtr.Zero, IntPtr.Zero);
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
            _shakeTimer?.Stop();
            _shakeTimer = null;

            if (_originalWindowRect is NativeRect original)
            {
                int width = original.Right - original.Left;
                int height = original.Bottom - original.Top;

                if (SetWindowPos(window, IntPtr.Zero, original.Left, original.Top, width, height,
                    SwpNoZOrder | SwpNoActivate | SwpShowWindow))
                    _lastWindowRect = original;
            }

            if (_originalWindowStyle is IntPtr originalStyle)
                SetWindowLongPtr(window, GwlStyle, originalStyle);

            if (_originalWindowExtendedStyle is IntPtr originalExtendedStyle)
                SetWindowLongPtr(window, GwlExStyle, originalExtendedStyle);

            SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0,
                SwpNoZOrder | SwpNoActivate | SwpNoMove | SwpNoSize | SwpFrameChanged);

            if (_originalWindowTitle is string originalTitle)
                SetWindowText(window, originalTitle);

            SendMessage(window, 0x0080, new IntPtr(1), _originalLargeIcon);
            SendMessage(window, 0x0080, IntPtr.Zero, _originalSmallIcon);
            if (_customWindowIcon != IntPtr.Zero)
            {
                DestroyIcon(_customWindowIcon);
                _customWindowIcon = IntPtr.Zero;
            }
        }

        private static void EditRobloxWindow(IntPtr window, JsonElement data)
        {
            if (data.ValueKind != JsonValueKind.Object)
                return;

            bool hasGeometry =
                data.TryGetProperty("x", out _) ||
                data.TryGetProperty("y", out _) ||
                data.TryGetProperty("width", out _) ||
                data.TryGetProperty("height", out _);

            if (hasGeometry)
                ApplyWindowData(window, data);

            if (data.TryGetProperty("title", out JsonElement titleElement) &&
                titleElement.ValueKind == JsonValueKind.String)
            {
                string title = titleElement.GetString() ?? String.Empty;
                if (title.Length <= 128)
                    SetWindowText(window, title);
            }

            if (data.TryGetProperty("borderless", out JsonElement borderlessElement) &&
                (borderlessElement.ValueKind == JsonValueKind.True || borderlessElement.ValueKind == JsonValueKind.False))
                ApplyBorderless(window, borderlessElement.GetBoolean());

            if (data.TryGetProperty("transparency", out _))
                ApplyTransparency(window, data);

            if (data.TryGetProperty("shake", out JsonElement shakeElement) &&
                shakeElement.ValueKind == JsonValueKind.True)
                StartWindowShake(window, data);

            if (TryGetString(data, "icon", out string iconId))
                ApplyWindowIcon(window, iconId);
        }

        private static void StartWindowShake(IntPtr window, JsonElement data)
        {
            // Restore an earlier shake before capturing the new starting position.
            StopWindowShake(true);

            if (!GetWindowRect(window, out NativeRect baseRect))
                return;

            int durationMs = TryGetInt(data, "shakeDurationMs", out int requestedDuration)
                ? Math.Clamp(requestedDuration, 100, 2000)
                : 700;

            int intensity = TryGetInt(data, "shakeIntensity", out int requestedIntensity)
                ? Math.Clamp(requestedIntensity, 1, 12)
                : 5;

            var stopwatch = Stopwatch.StartNew();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };

            _shakeWindow = window;
            _shakeBaseRect = baseRect;
            _shakeTimer = timer;

            timer.Tick += (_, _) =>
            {
                if (!ReferenceEquals(_shakeTimer, timer))
                {
                    timer.Stop();
                    return;
                }

                if (stopwatch.ElapsedMilliseconds >= durationMs || !IsWindow(window))
                {
                    StopWindowShake(true);
                    return;
                }

                double elapsed = stopwatch.Elapsed.TotalSeconds;
                double progress = Math.Clamp(stopwatch.Elapsed.TotalMilliseconds / durationMs, 0d, 1d);

                // Ease the movement in and out so it does not abruptly start or stop.
                double fadeIn = Math.Clamp(progress * 10d, 0d, 1d);
                double fadeOut = Math.Clamp((1d - progress) * 6d, 0d, 1d);
                double envelope = Math.Min(fadeIn, fadeOut);
                envelope = envelope * envelope * (3d - 2d * envelope);

                // Blend two smooth oscillations per axis instead of jumping to random pixels.
                double phase = Math.PI * 2d * elapsed;
                double xWave =
                    (Math.Sin(phase * 10.5d) * 0.68d) +
                    (Math.Sin(phase * 16.5d + 0.75d) * 0.32d);
                double yWave =
                    (Math.Sin(phase * 8.5d + 1.1d) * 0.68d) +
                    (Math.Sin(phase * 14d + 2.0d) * 0.32d);

                int dx = (int)Math.Round(xWave * intensity * envelope);
                int dy = (int)Math.Round(yWave * intensity * envelope);
                int width = baseRect.Right - baseRect.Left;
                int height = baseRect.Bottom - baseRect.Top;

                SetWindowPos(window, IntPtr.Zero, baseRect.Left + dx, baseRect.Top + dy, width, height,
                    SwpNoZOrder | SwpNoActivate | SwpShowWindow);
            };

            timer.Start();
            App.Logger.WriteLine("BloxstrapRpcReader",
                $"Started smooth window shake ({durationMs} ms, intensity {intensity}).");
        }

        private static void StopWindowShake(bool restorePosition)
        {
            DispatcherTimer? timer = _shakeTimer;
            IntPtr window = _shakeWindow;
            NativeRect? baseRect = _shakeBaseRect;

            _shakeTimer = null;
            _shakeWindow = IntPtr.Zero;
            _shakeBaseRect = null;
            timer?.Stop();

            if (!restorePosition || window == IntPtr.Zero || !baseRect.HasValue || !IsWindow(window))
                return;

            NativeRect rect = baseRect.Value;
            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;

            SetWindowPos(window, IntPtr.Zero, rect.Left, rect.Top, width, height,
                SwpNoZOrder | SwpNoActivate | SwpShowWindow);
        }

        private static void ApplyWindowIcon(IntPtr window, string iconId)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(
                iconId, @"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}\z",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "EditRobloxWindow rejected an invalid icon ID.");
                return;
            }

            string iconPath = Path.Combine(GetDesktopActionsDirectory(), "Files", iconId + ".ico");
            if (!File.Exists(iconPath))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Window icon '{iconId}.ico' was not found in the DesktopActions Files folder.");
                return;
            }

            IntPtr icon = LoadImage(IntPtr.Zero, iconPath, 1, 0, 0, 0x0010);
            if (icon == IntPtr.Zero)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Could not load window icon '{iconId}.ico'.");
                return;
            }

            SendMessage(window, 0x0080, new IntPtr(1), icon);
            SendMessage(window, 0x0080, IntPtr.Zero, icon);

            if (_customWindowIcon != IntPtr.Zero)
                DestroyIcon(_customWindowIcon);

            _customWindowIcon = icon;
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

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

        private static string GetWindowTitle(IntPtr window)
        {
            var title = new StringBuilder(512);
            GetWindowText(window, title, title.Capacity);
            return title.ToString();
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadImage(IntPtr instance, string name, uint type, int desiredWidth, int desiredHeight, uint loadFlags);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr hIcon);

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
