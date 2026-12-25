using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using XamlAnimatedGif;

namespace Bloxstrap.RobloxInterfaces
{
    /// <summary>
    /// Displays an animated GIF in a non-interactive WPF window parented to the desktop WorkerW.
    /// The window is kept behind desktop icons and cannot receive user input.
    /// </summary>
    public static class AnimatedWallpaperManager
    {
        private static Window? _wallpaperWindow;

        private const uint SmtoNormal = 0x0000;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private const int GwlStyle = -16;
        private const int GwlExStyle = -20;
        private const long WsExTransparent = 0x00000020L;
        private const long WsExNoActivate = 0x08000000L;
        private const long WsExToolWindow = 0x00000080L;
        private const long WsChild = 0x40000000L;
        private const long WsPopup = unchecked((long)0x80000000);

        public static void SetAnimatedWallpaper(string path)
        {
            if (!File.Exists(path) || !String.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Animated wallpaper must be an existing GIF file.", nameof(path));

            Application.Current.Dispatcher.Invoke(() =>
            {
                StopInternal();

                var image = new Image
                {
                    Stretch = Stretch.UniformToFill,
                    IsHitTestVisible = false,
                    Focusable = false
                };

                AnimationBehavior.SetSourceUri(image, new Uri(Path.GetFullPath(path), UriKind.Absolute));
                AnimationBehavior.SetRepeatBehavior(image, RepeatBehavior.Forever);

                var window = new Window
                {
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Topmost = false,
                    Background = Brushes.Black,
                    Left = SystemParameters.VirtualScreenLeft,
                    Top = SystemParameters.VirtualScreenTop,
                    Width = SystemParameters.VirtualScreenWidth,
                    Height = SystemParameters.VirtualScreenHeight,
                    Content = image
                };

                IntPtr handle = new WindowInteropHelper(window).EnsureHandle();
                IntPtr workerWindow = FindDesktopWorkerWindow();

                if (workerWindow == IntPtr.Zero)
                {
                    window.Close();
                    throw new InvalidOperationException("Could not locate the Windows desktop wallpaper host window.");
                }

                long style = GetWindowLongPtr(handle, GwlStyle).ToInt64();
                style = (style & ~WsPopup) | WsChild;
                SetWindowLongPtr(handle, GwlStyle, new IntPtr(style));

                long extendedStyle = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
                extendedStyle |= WsExTransparent | WsExNoActivate | WsExToolWindow;
                SetWindowLongPtr(handle, GwlExStyle, new IntPtr(extendedStyle));

                SetParent(handle, workerWindow);
                window.Show();

                SetWindowPos(
                    handle,
                    IntPtr.Zero,
                    (int)Math.Floor(SystemParameters.VirtualScreenLeft),
                    (int)Math.Floor(SystemParameters.VirtualScreenTop),
                    (int)Math.Ceiling(SystemParameters.VirtualScreenWidth),
                    (int)Math.Ceiling(SystemParameters.VirtualScreenHeight),
                    SwpNoActivate | SwpShowWindow);

                _wallpaperWindow = window;
            });
        }

        public static void Stop()
        {
            if (Application.Current is null)
                return;

            Application.Current.Dispatcher.Invoke(StopInternal);
        }

        private static void StopInternal()
        {
            if (_wallpaperWindow is null)
                return;

            try
            {
                _wallpaperWindow.Close();
            }
            finally
            {
                _wallpaperWindow = null;
            }
        }

        private static IntPtr FindDesktopWorkerWindow()
        {
            IntPtr progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
                SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, SmtoNormal, 1000, out _);

            IntPtr workerWindow = IntPtr.Zero;

            EnumWindows((topWindow, _) =>
            {
                IntPtr shellView = FindWindowEx(topWindow, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (shellView != IntPtr.Zero)
                {
                    workerWindow = FindWindowEx(IntPtr.Zero, topWindow, "WorkerW", null);
                    return false;
                }

                return true;
            }, IntPtr.Zero);

            return workerWindow;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string? className, string? windowName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetParent(IntPtr child, IntPtr newParent);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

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
            return IntPtr.Size == 8 ? GetWindowLong64(hWnd, index) : new IntPtr(GetWindowLong32(hWnd, index));
        }

        private static IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value)
        {
            return IntPtr.Size == 8
                ? SetWindowLong64(hWnd, index, value)
                : new IntPtr(SetWindowLong32(hWnd, index, value.ToInt32()));
        }
    }
}
