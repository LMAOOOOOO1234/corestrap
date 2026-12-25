using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Bloxstrap.RobloxInterfaces
{
    /// <summary>
    /// Reversible horror presentation effects rendered in Corestrap-owned windows.
    /// These effects do not change Windows security UI, lock the desktop, or block input.
    /// </summary>
    public static class HorrorEffectManager
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
        private static readonly Dictionary<Window, DispatcherTimer> CloseTimers = new();
        private static readonly HashSet<Window> ActiveWindows = new();
        private static readonly List<DispatcherTimer> ActiveTimers = new();
        private static Window? _videoWindow;
        private static MediaElement? _videoPlayer;
        private static string? _videoPath;
        private static bool _videoPlaybackEnded;

        private static string RootDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Corestrap",
            "DesktopActions");

        private static string ImagesDirectory => Path.Combine(RootDirectory, "Images");
        private static string VideosDirectory => Path.Combine(RootDirectory, "Videos");

        public static void ShowOverlay(JsonElement data)
        {
            string title = GetString(data, "title", "SIGNAL LOST", 100);
            string message = GetString(data, "message", "The connection has been interrupted.", 1500);
            int duration = GetInt(data, "durationMs", 5000, 500, 15000);
            bool flicker = GetBool(data, "flicker", false);
            bool glitch = GetBool(data, "glitch", false);
            bool scanlines = GetBool(data, "scanlines", true);
            string style = GetString(data, "style", "dark", 24);

            Color background = String.Equals(style, "blue", StringComparison.OrdinalIgnoreCase)
                ? Color.FromRgb(0, 28, 62)
                : Color.FromRgb(3, 3, 3);

            var root = new Grid { Background = new SolidColorBrush(background) };
            var stack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(32)
            };

            stack.Children.Add(new TextBlock
            {
                Text = title.ToUpperInvariant(),
                Foreground = Brushes.White,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 42,
                FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 18)
            });

            stack.Children.Add(new TextBlock
            {
                Text = message,
                Foreground = Brushes.Gainsboro,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 20,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 1000
            });

            stack.Children.Add(CreateEscapeHint());
            root.Children.Add(stack);

            var glitchLayer = new Canvas { IsHitTestVisible = false };
            if (glitch)
                root.Children.Add(glitchLayer);

            if (scanlines)
                AddScanlines(root);

            Window window = CreateFullscreenWindow(root, "Corestrap horror overlay");
            window.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                    CloseWindow(window);
            };

            if (flicker || glitch)
            {
                var random = new Random();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(85) };
                DateTime end = DateTime.UtcNow.AddMilliseconds(duration);
                timer.Tick += (_, _) =>
                {
                    if (!window.IsVisible || DateTime.UtcNow >= end)
                    {
                        timer.Stop();
                        ActiveTimers.Remove(timer);
                        CloseWindow(window);
                        return;
                    }

                    if (flicker)
                        window.Opacity = random.Next(0, 5) == 0 ? 0.68d : 1d;

                    if (glitch)
                    {
                        glitchLayer.Children.Clear();
                        int screenWidth = Math.Max(1, (int)SystemParameters.PrimaryScreenWidth);
                        int screenHeight = Math.Max(1, (int)SystemParameters.PrimaryScreenHeight);
                        int bars = random.Next(1, 4);

                        for (int i = 0; i < bars; i++)
                        {
                            var bar = new System.Windows.Shapes.Rectangle
                            {
                                Width = random.Next(Math.Max(1, screenWidth / 5), screenWidth + 1),
                                Height = random.Next(2, 10),
                                Fill = Brushes.White,
                                Opacity = random.Next(8, 36) / 100d
                            };
                            Canvas.SetLeft(bar, random.Next(0, screenWidth));
                            Canvas.SetTop(bar, random.Next(0, screenHeight));
                            glitchLayer.Children.Add(bar);
                        }
                    }
                };
                ActiveTimers.Add(timer);
                timer.Start();
            }
            else
            {
                CloseAfter(window, duration);
            }
        }

        public static void ShowFakeCrashScreen(JsonElement data)
        {
            string message = GetString(data, "message", "Your device ran into a problem and needs to restart.", 1200);
            int duration = GetInt(data, "durationMs", 7000, 1000, 15000);

            var root = new Grid { Background = new SolidColorBrush(Color.FromRgb(0, 54, 100)) };
            var stack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 1050,
                Margin = new Thickness(54)
            };

            stack.Children.Add(new TextBlock
            {
                Text = ":(",
                Foreground = Brushes.White,
                FontSize = 112,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI Light"),
                Margin = new Thickness(0, 0, 0, 20)
            });

            stack.Children.Add(new TextBlock
            {
                Text = message,
                Foreground = Brushes.White,
                FontSize = 29,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 22)
            });

            stack.Children.Add(new TextBlock
            {
                Text = "SIMULATED SCREEN  |  PRESS ESC TO CLOSE",
                Foreground = Brushes.LightGray,
                FontSize = 15,
                FontFamily = new System.Windows.Media.FontFamily("Consolas")
            });

            root.Children.Add(stack);
            Window window = CreateFullscreenWindow(root, "Simulated crash screen");
            window.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                    CloseWindow(window);
            };
            CloseAfter(window, duration);
        }

        public static void ShowErrorDialog(JsonElement data)
        {
            string title = GetString(data, "title", "SYSTEM ERROR", 100);
            string message = GetString(data, "message", "An unexpected error occurred.", 1500);

            var root = new Grid { Margin = new Thickness(20) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var heading = new TextBlock
            {
                Text = title,
                FontSize = 21,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                Margin = new Thickness(0, 0, 0, 12)
            };
            Grid.SetRow(heading, 0);
            root.Children.Add(heading);

            var body = new TextBlock
            {
                Text = message,
                FontSize = 15,
                Foreground = Brushes.Gainsboro,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetRow(body, 1);
            root.Children.Add(body);

            var close = new Button
            {
                Content = "Close",
                Width = 90,
                Height = 32,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };
            Grid.SetRow(close, 2);
            root.Children.Add(close);

            Window window = CreateEffectWindow(root, 500, 260, title);
            close.Click += (_, _) => CloseWindow(window);
            window.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                    CloseWindow(window);
            };
            CloseAfter(window, GetInt(data, "durationMs", 12000, 1000, 20000));
        }

        public static void ShowNotification(JsonElement data)
        {
            string title = GetString(data, "title", "CORESTRAP", 100);
            string message = GetString(data, "message", " ", 500);
            int duration = GetInt(data, "durationMs", 3500, 1000, 10000);

            var root = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(18, 18, 18)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(100, 100, 100)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(18)
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = title,
                Foreground = Brushes.White,
                FontSize = 17,
                FontWeight = FontWeights.SemiBold
            });
            stack.Children.Add(new TextBlock
            {
                Text = message,
                Foreground = Brushes.Gainsboro,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            });
            root.Child = stack;

            var window = new Window
            {
                Width = 360,
                Height = 135,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                ShowActivated = false,
                Background = Brushes.Transparent,
                AllowsTransparency = true,
                Content = root,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = Math.Max(0, SystemParameters.WorkArea.Right - 380),
                Top = Math.Max(0, SystemParameters.WorkArea.Bottom - 155)
            };

            RegisterWindow(window);
            window.Show();
            CloseAfter(window, duration);
        }

        public static void TypeText(JsonElement data)
        {
            string content = GetString(data, "text", "...", 2500);
            int speed = GetInt(data, "charactersPerSecond", 35, 1, 120);
            int duration = GetInt(data, "durationMs", 15000, 1000, 30000);

            var display = new TextBlock
            {
                Text = String.Empty,
                Foreground = Brushes.White,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 20,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(24)
            };

            var root = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(3, 3, 3)),
                BorderBrush = Brushes.DimGray,
                BorderThickness = new Thickness(1),
                Child = display
            };

            Window window = CreateEffectWindow(root, 760, 320, "Corestrap terminal");
            window.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                    CloseWindow(window);
            };

            int index = 0;
            var timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(Math.Max(8, 1000 / speed))
            };

            timer.Tick += (_, _) =>
            {
                if (!window.IsVisible || index >= content.Length)
                {
                    timer.Stop();
                    ActiveTimers.Remove(timer);
                    return;
                }

                display.Text += content[index++];
            };

            ActiveTimers.Add(timer);
            timer.Start();
            CloseAfter(window, duration);
        }

        public static void ShowImage(JsonElement data)
        {
            if (!TryResolveMediaFile(data, ImagesDirectory, new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif" }, out string path))
                return;

            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri(path, UriKind.Absolute);
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();

                var root = new Border
                {
                    Background = Brushes.Black,
                    Padding = new Thickness(12),
                    Child = new Image { Source = image, Stretch = Stretch.Uniform }
                };

                Window window = CreateFullscreenWindow(root, "Corestrap image viewer");
                window.KeyDown += (_, e) =>
                {
                    if (e.Key == Key.Escape)
                        CloseWindow(window);
                };
                CloseAfter(window, GetInt(data, "durationMs", 10000, 1000, 30000));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is InvalidOperationException)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Could not show local image: {ex.Message}");
            }
        }

        public static void PlayVideo(JsonElement data)
        {
            if (!TryResolveMediaFile(data, VideosDirectory, new[] { ".mp4" }, out string path))
                return;

            // Multiple log lines or repeated key events must not keep restarting the same video.
            if (_videoPlayer is not null &&
                _videoWindow is { IsVisible: true } &&
                String.Equals(_videoPath, path, StringComparison.OrdinalIgnoreCase) &&
                !_videoPlaybackEnded)
            {
                App.Logger.WriteLine("BloxstrapRpcReader",
                    $"Ignored duplicate PlayVideo request for '{Path.GetFileName(path)}'; it is already playing or loading.");
                return;
            }

            StopVideo();

            double volume = GetDouble(data, "volume", 0.8d, 0d, 1d);
            bool loop = GetBool(data, "loop", false);

            var player = new MediaElement
            {
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Stop,
                Stretch = Stretch.Uniform,
                Volume = volume,
                IsMuted = false,
                ScrubbingEnabled = true
            };

            var root = new Grid { Background = Brushes.Black };
            root.Children.Add(player);

            var hint = new TextBlock
            {
                Text = "PRESS ESC TO CLOSE",
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(16),
                Padding = new Thickness(8),
                IsHitTestVisible = false
            };
            root.Children.Add(hint);

            Window window = CreateFullscreenWindow(root, "Corestrap video", false);
            _videoWindow = window;
            _videoPlayer = player;
            _videoPath = path;
            _videoPlaybackEnded = false;

            player.MediaOpened += (_, _) =>
            {
                player.IsMuted = false;
                player.Volume = volume;

                // Run Play after WPF has completed the MediaOpened event and laid out the
                // video surface. This avoids starting against a not-yet-presented window.
                player.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!ReferenceEquals(_videoPlayer, player) || !window.IsVisible)
                        return;

                    player.Position = TimeSpan.Zero;
                    player.Play();

                    string audioState = player.HasAudio ? "audio track detected" : "no audio track detected";
                    string duration = player.NaturalDuration.HasTimeSpan
                        ? player.NaturalDuration.TimeSpan.ToString()
                        : "unknown";

                    App.Logger.WriteLine("BloxstrapRpcReader",
                        $"Started video '{Path.GetFileName(path)}' (duration={duration}, {audioState}, video={player.HasVideo}, volume={player.Volume:0.00}).");

                    // Log a few playback-position samples to distinguish a running decoder
                    // from a media file that opens but never advances.
                    var playbackProbe = new DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(750)
                    };
                    int probeCount = 0;
                    TimeSpan previousPosition = player.Position;
                    playbackProbe.Tick += (_, _) =>
                    {
                        if (!ReferenceEquals(_videoPlayer, player) || !window.IsVisible || probeCount >= 4)
                        {
                            playbackProbe.Stop();
                            ActiveTimers.Remove(playbackProbe);
                            return;
                        }

                        probeCount++;
                        TimeSpan currentPosition = player.Position;
                        App.Logger.WriteLine("BloxstrapRpcReader",
                            $"Video playback probe {probeCount}: position={currentPosition}, advanced={currentPosition > previousPosition}.");
                        previousPosition = currentPosition;
                    };
                    ActiveTimers.Add(playbackProbe);
                    playbackProbe.Start();
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            };

            player.MediaFailed += (_, args) =>
            {
                string error = args.ErrorException?.GetBaseException().Message ?? "Unknown media decoder error.";
                App.Logger.WriteLine("BloxstrapRpcReader",
                    $"Could not play video '{Path.GetFileName(path)}': {error}");
                StopVideo();
            };

            player.MediaEnded += (_, _) =>
            {
                if (!ReferenceEquals(_videoPlayer, player))
                    return;

                if (loop)
                {
                    player.Position = TimeSpan.Zero;
                    player.Play();
                }
                else
                {
                    _videoPlaybackEnded = true;
                    App.Logger.WriteLine("BloxstrapRpcReader",
                        $"Finished playing video '{Path.GetFileName(path)}'.");
                }
            };

            window.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                    StopVideo();
            };

            window.Loaded += (_, _) =>
            {
                try
                {
                    player.Source = new Uri(path, UriKind.Absolute);
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Loading local MP4 '{Path.GetFileName(path)}'.");
                }
                catch (Exception ex)
                {
                    App.Logger.WriteLine("BloxstrapRpcReader",
                        $"Could not load video '{Path.GetFileName(path)}': {ex.Message}");
                    StopVideo();
                }
            };

            window.Show();
            window.Activate();
        }

        public static void PauseVideo()
        {
            _videoPlayer?.Pause();
        }

        public static void ResumeVideo()
        {
            _videoPlayer?.Play();
        }

        public static void SetVideoVolume(JsonElement data)
        {
            if (_videoPlayer is not null)
                _videoPlayer.Volume = GetDouble(data, "volume", _videoPlayer.Volume, 0d, 1d);
        }

        public static void StopVideo()
        {
            Window? window = _videoWindow;
            MediaElement? player = _videoPlayer;

            _videoWindow = null;
            _videoPlayer = null;
            _videoPath = null;
            _videoPlaybackEnded = false;

            if (window is null)
                return;

            try
            {
                player?.Stop();
            }
            catch (InvalidOperationException)
            {
            }

            CloseWindow(window);
        }

        public static async Task GenerateDeadAvatarImageAsync(JsonElement data)
        {
            if (!TryGetInt(data, "userId", out int userId) || userId <= 0)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "GenerateDeadImage requires a positive integer userId.");
                return;
            }

            try
            {
                string thumbnailEndpoint = "https://thumbnails.roblox.com/v1/users/avatar-headshot?userIds=" +
                    userId.ToString(CultureInfo.InvariantCulture) + "&size=420x420&format=Png&isCircular=false";

                using HttpResponseMessage response = await Http.GetAsync(thumbnailEndpoint).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));

                if (!document.RootElement.TryGetProperty("data", out JsonElement rows) ||
                    rows.ValueKind != JsonValueKind.Array ||
                    rows.GetArrayLength() == 0 ||
                    !rows[0].TryGetProperty("imageUrl", out JsonElement imageUrlElement) ||
                    imageUrlElement.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("Roblox did not return an avatar thumbnail.");

                string imageUrl = imageUrlElement.GetString() ?? String.Empty;
                if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out Uri? uri) ||
                    uri.Scheme != Uri.UriSchemeHttps ||
                    !uri.Host.EndsWith("rbxcdn.com", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Roblox returned an unexpected thumbnail URL.");

                byte[] sourceBytes = await Http.GetByteArrayAsync(uri).ConfigureAwait(false);
                BitmapSource avatar;

                using (var stream = new MemoryStream(sourceBytes))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.StreamSource = stream;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 512;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    avatar = bitmap;
                }

                BitmapSource grayscale = MakeGrayscale(avatar);
                string outputDirectory = ImagesDirectory;
                Directory.CreateDirectory(outputDirectory);
                string destination = Path.Combine(outputDirectory,
                    "dead-avatar-" + userId.ToString(CultureInfo.InvariantCulture) + "-" +
                    DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) + ".png");

                SaveDeadPoster(grayscale, destination);
                App.Logger.WriteLine("BloxstrapRpcReader", $"Generated monochrome DEAD avatar poster for Roblox user {userId}.");

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    using JsonDocument showRequest = JsonDocument.Parse(JsonSerializer.Serialize(new
                    {
                        fileName = Path.GetFileName(destination),
                        durationMs = 15000
                    }));
                    ShowImage(showRequest.RootElement);
                });
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Could not generate DEAD avatar image: {ex.Message}");
            }
        }

        public static void CloseAll()
        {
            StopVideo();

            foreach (DispatcherTimer timer in ActiveTimers.ToArray())
                timer.Stop();
            ActiveTimers.Clear();

            foreach (Window window in ActiveWindows.ToArray())
                CloseWindow(window);
        }

        private static BitmapSource MakeGrayscale(BitmapSource source)
        {
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int stride = converted.PixelWidth * 4;
            byte[] pixels = new byte[stride * converted.PixelHeight];
            converted.CopyPixels(pixels, stride, 0);

            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte blue = pixels[i];
                byte green = pixels[i + 1];
                byte red = pixels[i + 2];
                byte gray = (byte)Math.Clamp((int)(0.2126d * red + 0.7152d * green + 0.0722d * blue), 0, 255);
                pixels[i] = gray;
                pixels[i + 1] = gray;
                pixels[i + 2] = gray;
            }

            var bitmap = new WriteableBitmap(converted.PixelWidth, converted.PixelHeight, 96, 96, PixelFormats.Bgra32, null);
            bitmap.WritePixels(new Int32Rect(0, 0, converted.PixelWidth, converted.PixelHeight), pixels, stride, 0);
            bitmap.Freeze();
            return bitmap;
        }

        private static void SaveDeadPoster(BitmapSource avatar, string destination)
        {
            const int width = 512;
            const int height = 640;

            var visual = new DrawingVisual();
            using (DrawingContext drawing = visual.RenderOpen())
            {
                drawing.DrawRectangle(Brushes.Black, null, new Rect(0, 0, width, height));
                drawing.DrawImage(avatar, new Rect(0, 0, width, 512));

                var shadowPen = new Pen(Brushes.Black, 34);
                var xPen = new Pen(Brushes.White, 22);
                drawing.DrawLine(shadowPen, new Point(36, 36), new Point(476, 476));
                drawing.DrawLine(shadowPen, new Point(476, 36), new Point(36, 476));
                drawing.DrawLine(xPen, new Point(36, 36), new Point(476, 476));
                drawing.DrawLine(xPen, new Point(476, 36), new Point(36, 476));

                var text = new FormattedText(
                    "DEAD",
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(new System.Windows.Media.FontFamily("Consolas"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal),
                    76,
                    Brushes.White,
                    1d);

                drawing.DrawText(text, new Point((width - text.Width) / 2, 532));
            }

            var render = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            render.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(render));

            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            encoder.Save(output);
        }

        private static bool TryResolveMediaFile(JsonElement data, string directory, string[] allowedExtensions, out string path)
        {
            path = String.Empty;
            string fileName = GetString(data, "fileName", String.Empty, 128);
            if (String.IsNullOrWhiteSpace(fileName) ||
                !String.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
                fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !allowedExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "Media request rejected an invalid local file name or extension.");
                return false;
            }

            string root = Path.GetFullPath(directory);
            string candidate = Path.GetFullPath(Path.Combine(root, fileName));
            string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;

            if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Media file '{fileName}' was not found in the approved Corestrap folder.");
                return false;
            }

            path = candidate;
            return true;
        }

        private static Window CreateFullscreenWindow(UIElement content, string title, bool show = true)
        {
            var window = new Window
            {
                Title = title,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                ShowActivated = true,
                Background = Brushes.Black,
                WindowState = System.Windows.WindowState.Maximized,
                Content = content
            };

            RegisterWindow(window);
            if (show)
                window.Show();

            return window;
        }

        private static Window CreateEffectWindow(UIElement content, double width, double height, string title)
        {
            var window = new Window
            {
                Title = title,
                Width = width,
                Height = height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                WindowStyle = WindowStyle.SingleBorderWindow,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Background = new SolidColorBrush(Color.FromRgb(12, 12, 12)),
                Foreground = Brushes.White,
                Content = content
            };

            RegisterWindow(window);
            window.Show();
            return window;
        }

        private static void RegisterWindow(Window window)
        {
            ActiveWindows.Add(window);
            window.Closed += (_, _) =>
            {
                ActiveWindows.Remove(window);
                if (CloseTimers.TryGetValue(window, out DispatcherTimer? timer))
                {
                    timer.Stop();
                    CloseTimers.Remove(window);
                }
            };
        }

        private static void CloseAfter(Window window, int durationMs)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(durationMs) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                CloseTimers.Remove(window);
                if (window.IsVisible)
                    window.Close();
            };
            CloseTimers[window] = timer;
            timer.Start();
        }

        private static void CloseWindow(Window window)
        {
            if (CloseTimers.TryGetValue(window, out DispatcherTimer? timer))
            {
                timer.Stop();
                CloseTimers.Remove(window);
            }

            if (window.IsVisible)
                window.Close();
        }

        private static void AddScanlines(Grid root)
        {
            var lines = new Canvas { IsHitTestVisible = false };
            for (int i = 0; i < 180; i++)
            {
                lines.Children.Add(new System.Windows.Shapes.Rectangle
                {
                    Width = 4000,
                    Height = 1,
                    Fill = new SolidColorBrush(Color.FromArgb(38, 0, 0, 0)),
                    Margin = new Thickness(0, i * 6, 0, 0)
                });
            }

            root.Children.Add(lines);
        }

        private static TextBlock CreateEscapeHint()
        {
            return new TextBlock
            {
                Text = "PRESS ESC TO CLOSE",
                Foreground = Brushes.Gray,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 13,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 40, 0, 0)
            };
        }

        private static string GetString(JsonElement data, string name, string fallback, int maxLength)
        {
            if (data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty(name, out JsonElement element) ||
                element.ValueKind != JsonValueKind.String)
                return fallback;

            string value = element.GetString() ?? fallback;
            return value.Length > maxLength ? value.Substring(0, maxLength) : value;
        }

        private static bool GetBool(JsonElement data, string name, bool fallback)
        {
            return data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty(name, out JsonElement element) &&
                (element.ValueKind == JsonValueKind.True || element.ValueKind == JsonValueKind.False)
                ? element.GetBoolean()
                : fallback;
        }

        private static bool TryGetInt(JsonElement data, string name, out int value)
        {
            value = 0;

            return data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty(name, out JsonElement element) &&
                element.ValueKind == JsonValueKind.Number &&
                element.TryGetInt32(out value);
        }

        private static int GetInt(JsonElement data, string name, int fallback, int min, int max)
        {
            return data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty(name, out JsonElement element) &&
                element.ValueKind == JsonValueKind.Number &&
                element.TryGetInt32(out int value)
                ? Math.Clamp(value, min, max)
                : fallback;
        }

        private static double GetDouble(JsonElement data, string name, double fallback, double min, double max)
        {
            return data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty(name, out JsonElement element) &&
                element.ValueKind == JsonValueKind.Number &&
                element.TryGetDouble(out double value) &&
                !Double.IsNaN(value) &&
                !Double.IsInfinity(value)
                ? Math.Clamp(value, min, max)
                : fallback;
        }
    }
}
