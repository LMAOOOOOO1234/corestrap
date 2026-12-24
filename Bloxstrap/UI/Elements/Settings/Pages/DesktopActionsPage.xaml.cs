using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using Bloxstrap.RobloxInterfaces;

namespace Bloxstrap.UI.Elements.Settings.Pages
{
    public partial class DesktopActionsPage
    {
        private readonly string _outputDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Corestrap",
            "DesktopActions");

        private bool _loadingDesktopRpcSetting = true;

        public DesktopActionsPage()
        {
            InitializeComponent();
            OutputFolderTextBlock.Text = $"Created files are saved in: {_outputDirectory}";
            EnableDesktopRpcCheckBox.IsChecked = App.Settings.Prop.EnableDesktopActionsRPC;
            _loadingDesktopRpcSetting = false;
        }

        private void EnableDesktopRpcCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingDesktopRpcSetting)
                return;

            App.Settings.Prop.EnableDesktopActionsRPC = EnableDesktopRpcCheckBox.IsChecked == true;
            App.Settings.Save();

            StatusTextBlock.Text = App.Settings.Prop.EnableDesktopActionsRPC
                ? "Game-triggered desktop actions enabled. Restart Roblox for this setting to take effect."
                : "Game-triggered desktop actions disabled. Restart Roblox if a session is already running.";
        }

        private void OpenNotepad_Click(object sender, RoutedEventArgs e)
        {
            LaunchApprovedApplication("notepad.exe", "Notepad");
        }

        private void OpenCalculator_Click(object sender, RoutedEventArgs e)
        {
            LaunchApprovedApplication("calc.exe", "Calculator");
        }

        private void LaunchApprovedApplication(string executable, string displayName)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = executable,
                    UseShellExecute = true
                });

                StatusTextBlock.Text = $"{displayName} was opened.";
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                StatusTextBlock.Text = $"Windows could not open {displayName}: {ex.Message}";
            }
        }

        private void OpenAssetCatalog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                DesktopAssetManager.EnsureCatalogExists();
                string catalogPath = Path.Combine(_outputDirectory, "assets.json");

                Process.Start(new ProcessStartInfo
                {
                    FileName = "notepad.exe",
                    Arguments = "\"" + catalogPath + "\"",
                    UseShellExecute = true
                });

                StatusTextBlock.Text = "Opened assets.json. Save changes, then use an asset ID from the catalog in your Roblox request.";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                StatusTextBlock.Text = $"Could not open the asset catalog: {ex.Message}";
            }
        }

        private void OpenOutputFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(_outputDirectory);

                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + _outputDirectory + "\"",
                    UseShellExecute = true
                });

                StatusTextBlock.Text = "Opened the Corestrap DesktopActions folder.";
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                StatusTextBlock.Text = $"Could not open the output folder: {ex.Message}";
            }
        }

        private void CreateTextFile_Click(object sender, RoutedEventArgs e)
        {
            string fileName = (FileNameTextBox.Text ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(fileName))
            {
                StatusTextBlock.Text = "Enter a file name.";
                return;
            }

            if (!fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                fileName += ".txt";

            string baseName = Path.GetFileNameWithoutExtension(fileName);

            if (string.IsNullOrWhiteSpace(baseName) ||
                baseName.Length > 64 ||
                baseName == "." ||
                baseName == ".." ||
                baseName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                baseName.Any(ch => !(char.IsLetterOrDigit(ch) || ch == ' ' || ch == '-' || ch == '_' || ch == '.')))
            {
                StatusTextBlock.Text = "Use a simple file name containing letters, numbers, spaces, dots, hyphens or underscores (up to 64 characters).";
                return;
            }

            string content = FileContentTextBox.Text ?? string.Empty;

            if (content.Length > 32768)
            {
                StatusTextBlock.Text = "Text content is too long. The limit is 32,768 characters.";
                return;
            }

            var confirmation = Frontend.ShowMessageBox(
                $"This will create a new text file named '{fileName}' inside:\n\n{_outputDirectory}\n\nIt will then open that file in Notepad. Existing files will not be overwritten. Continue?",
                MessageBoxImage.Warning,
                MessageBoxButton.YesNo);

            if (confirmation != MessageBoxResult.Yes)
            {
                StatusTextBlock.Text = "File creation cancelled.";
                return;
            }

            try
            {
                Directory.CreateDirectory(_outputDirectory);

                string destination = Path.GetFullPath(Path.Combine(_outputDirectory, fileName));
                string expectedPrefix = Path.GetFullPath(_outputDirectory) + Path.DirectorySeparatorChar;

                if (!destination.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    StatusTextBlock.Text = "The selected file name is not allowed.";
                    return;
                }

                using (var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                using (var writer = new StreamWriter(stream))
                {
                    writer.Write(content);
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = "notepad.exe",
                    Arguments = "\"" + destination + "\"",
                    UseShellExecute = true
                });

                StatusTextBlock.Text = $"Created and opened '{fileName}'.";
            }
            catch (IOException ex)
            {
                StatusTextBlock.Text = $"The file could not be created. It may already exist. {ex.Message}";
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception || ex is UnauthorizedAccessException)
            {
                StatusTextBlock.Text = $"The action could not be completed: {ex.Message}";
            }
        }
    }
}
