using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

using Bloxstrap.RobloxInterfaces;
using Bloxstrap.UI.ViewModels.Settings;

namespace Bloxstrap.UI.Elements.Settings.Pages
{
    /// <summary>
    /// Interaction logic for IntegrationsPage.xaml
    /// </summary>
    public partial class IntegrationsPage
    {
        private bool _loadingDesktopSettings = true;

        private readonly string _desktopActionsDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Corestrap",
            "DesktopActions");

        public IntegrationsPage()
        {
            DataContext = new IntegrationsViewModel();
            InitializeComponent();

            DesktopAppManager.EnsureCatalogExists();
            CustomActionManager.EnsureCatalogExists();
            DesktopAudioManager.EnsureCatalogExists();
            EnableWindowRpcCheckBox.IsChecked = App.Settings.Prop.EnableBloxstrapRPC;
            EnableDesktopRpcCheckBox.IsChecked = App.Settings.Prop.EnableDesktopActionsRPC;
            SkipAssetConfirmationCheckBox.IsChecked = App.Settings.Prop.SkipDesktopAssetConfirmation;
            _loadingDesktopSettings = false;
        }

        private void WindowRpcSetting_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingDesktopSettings)
                return;

            App.Settings.Prop.EnableBloxstrapRPC = EnableWindowRpcCheckBox.IsChecked == true;
            App.Settings.Save();
        }

        private void DesktopRpcSetting_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingDesktopSettings)
                return;

            App.Settings.Prop.EnableDesktopActionsRPC = EnableDesktopRpcCheckBox.IsChecked == true;
            App.Settings.Save();
        }

        private void SkipAssetConfirmationSetting_Changed(object sender, RoutedEventArgs e)
        {
            if (_loadingDesktopSettings)
                return;

            App.Settings.Prop.SkipDesktopAssetConfirmation = SkipAssetConfirmationCheckBox.IsChecked == true;
            App.Settings.Save();
        }

        private void OpenAssetCatalog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                DesktopAssetManager.EnsureCatalogExists();
                string catalogPath = Path.Combine(_desktopActionsDirectory, "assets.json");

                Process.Start(new ProcessStartInfo
                {
                    FileName = "notepad.exe",
                    Arguments = "\"" + catalogPath + "\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                Frontend.ShowMessageBox($"Could not open the asset catalog: {ex.Message}", MessageBoxImage.Error, MessageBoxButton.OK);
            }
        }

        private void OpenCustomActionsCatalog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CustomActionManager.EnsureCatalogExists();
                string catalogPath = Path.Combine(_desktopActionsDirectory, "actions.json");

                Process.Start(new ProcessStartInfo
                {
                    FileName = "notepad.exe",
                    Arguments = "\"" + catalogPath + "\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                Frontend.ShowMessageBox($"Could not open the custom actions catalog: {ex.Message}", MessageBoxImage.Error, MessageBoxButton.OK);
            }
        }

        private void OpenAppCatalog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                DesktopAppManager.EnsureCatalogExists();
                string catalogPath = Path.Combine(_desktopActionsDirectory, "apps.json");

                Process.Start(new ProcessStartInfo
                {
                    FileName = "notepad.exe",
                    Arguments = "\"" + catalogPath + "\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                Frontend.ShowMessageBox($"Could not open the app catalog: {ex.Message}", MessageBoxImage.Error, MessageBoxButton.OK);
            }
        }

        private void OpenSoundCatalog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                DesktopAudioManager.EnsureCatalogExists();
                string catalogPath = Path.Combine(_desktopActionsDirectory, "sounds.json");

                Process.Start(new ProcessStartInfo
                {
                    FileName = "notepad.exe",
                    Arguments = "\"" + catalogPath + "\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                Frontend.ShowMessageBox($"Could not open the sound catalog: {ex.Message}", MessageBoxImage.Error, MessageBoxButton.OK);
            }
        }

        private void OpenAssetFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(_desktopActionsDirectory);
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + _desktopActionsDirectory + "\"",
                    UseShellExecute = true
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                Frontend.ShowMessageBox($"Could not open the asset folder: {ex.Message}", MessageBoxImage.Error, MessageBoxButton.OK);
            }
        }

        public void CustomIntegrationSelection(object sender, SelectionChangedEventArgs e)
        {
            IntegrationsViewModel viewModel = (IntegrationsViewModel)DataContext;
            viewModel.SelectedCustomIntegration = (CustomIntegration)((ListBox)sender).SelectedItem;
            viewModel.OnPropertyChanged(nameof(viewModel.SelectedCustomIntegration));
        }
    }
}
