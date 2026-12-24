using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Bloxstrap.RobloxInterfaces;

using Forms = System.Windows.Forms;

namespace Bloxstrap.UI.Elements.Settings.Pages
{
    public partial class WindowManagerPage
    {
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private bool _loadingRpcSetting = true;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hWnd,
            IntPtr hWndInsertAfter,
            int x,
            int y,
            int width,
            int height,
            uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

        public WindowManagerPage()
        {
            InitializeComponent();
            EnableRpcCheckBox.IsChecked = App.Settings.Prop.EnableBloxstrapRPC;
            BloxstrapRpcReader.IsEnabled = App.Settings.Prop.EnableBloxstrapRPC;
            _loadingRpcSetting = false;
            RefreshWindowStatus();
        }

        private void EnableRpcCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingRpcSetting)
                return;

            bool enabled = EnableRpcCheckBox.IsChecked == true;
            App.Settings.Prop.EnableBloxstrapRPC = enabled;
            App.Settings.Save();
            BloxstrapRpcReader.IsEnabled = enabled;

            StatusTextBlock.Text = enabled
                ? "BloxstrapRPC window control is enabled for this and future Roblox sessions."
                : "BloxstrapRPC window control is disabled.";
        }

        private void Preset720p_Click(object sender, RoutedEventArgs e) => SetSize(1280, 720);

        private void Preset900p_Click(object sender, RoutedEventArgs e) => SetSize(1600, 900);

        private void Preset1080p_Click(object sender, RoutedEventArgs e) => SetSize(1920, 1080);

        private void Preset1440p_Click(object sender, RoutedEventArgs e) => SetSize(2560, 1440);

        private void SetSize(int width, int height)
        {
            WidthTextBox.Text = width.ToString();
            HeightTextBox.Text = height.ToString();
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshWindowStatus();

        private void RefreshWindowStatus()
        {
            IntPtr handle = FindRobloxWindow();

            if (handle == IntPtr.Zero)
            {
                StatusTextBlock.Text = "No active Roblox Player window was found. Start a game and try again.";
                return;
            }

            if (GetWindowRect(handle, out NativeRect rect))
            {
                int width = rect.Right - rect.Left;
                int height = rect.Bottom - rect.Top;
                StatusTextBlock.Text = $"Roblox Player detected — current outer window size: {width} × {height}.";
            }
            else
            {
                StatusTextBlock.Text = "Roblox Player was detected. Window dimensions could not be read.";
            }
        }

        private void ApplyButton_Click(object sender, RoutedEventArgs e)
        {
            if (!int.TryParse(WidthTextBox.Text, out int width) ||
                !int.TryParse(HeightTextBox.Text, out int height))
            {
                StatusTextBlock.Text = "Enter numeric width and height values.";
                return;
            }

            if (width < 320 || width > 7680 || height < 240 || height > 4320)
            {
                StatusTextBlock.Text = "Choose a size between 320 × 240 and 7680 × 4320.";
                return;
            }

            IntPtr handle = FindRobloxWindow();

            if (handle == IntPtr.Zero)
            {
                StatusTextBlock.Text = "No active Roblox Player window was found. Start a game and try again.";
                return;
            }

            int x;
            int y;

            if (CenterWindowCheckBox.IsChecked == true)
            {
                var bounds = Forms.Screen.FromHandle(handle).WorkingArea;
                x = bounds.Left + (bounds.Width - width) / 2;
                y = bounds.Top + (bounds.Height - height) / 2;
            }
            else if (GetWindowRect(handle, out NativeRect currentRect))
            {
                x = currentRect.Left;
                y = currentRect.Top;
            }
            else
            {
                var bounds = Forms.Screen.FromHandle(handle).WorkingArea;
                x = bounds.Left;
                y = bounds.Top;
            }

            bool success = SetWindowPos(
                handle,
                IntPtr.Zero,
                x,
                y,
                width,
                height,
                SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);

            if (!success)
            {
                int error = Marshal.GetLastWin32Error();
                StatusTextBlock.Text = $"Windows could not resize the Roblox window (error {error}). If the game is fullscreen, switch to windowed mode and retry.";
                return;
            }

            StatusTextBlock.Text = $"Applied {width} × {height}. This changes the outer window size, not Roblox's internal render resolution.";
        }

        private static IntPtr FindRobloxWindow()
        {
            foreach (Process process in Process.GetProcessesByName("RobloxPlayerBeta"))
            {
                using (process)
                {
                    try
                    {
                        if (!process.HasExited && process.MainWindowHandle != IntPtr.Zero)
                            return process.MainWindowHandle;
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
            }

            return IntPtr.Zero;
        }
    }
}
