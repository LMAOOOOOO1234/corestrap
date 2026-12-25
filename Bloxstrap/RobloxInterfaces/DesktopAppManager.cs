using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;

namespace Bloxstrap.RobloxInterfaces
{
    /// <summary>
    /// Launches only applications registered locally by the PC owner.
    /// Roblox messages can select an app ID, but cannot supply an executable path or arguments.
    /// </summary>
    public static class DesktopAppManager
    {
        private static string DesktopActionsDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Corestrap",
            "DesktopActions");

        private static string CatalogPath => Path.Combine(DesktopActionsDirectory, "apps.json");

        private const string CatalogTemplate = @"{
  ""apps"": [
    {
      ""id"": ""notepad"",
      ""name"": ""Notepad"",
      ""path"": ""notepad.exe"",
      ""enabled"": true
    },
    {
      ""id"": ""calculator"",
      ""name"": ""Calculator"",
      ""path"": ""calc.exe"",
      ""enabled"": true
    }
  ]
}
";

        public static void EnsureCatalogExists()
        {
            Directory.CreateDirectory(DesktopActionsDirectory);

            if (!File.Exists(CatalogPath))
                File.WriteAllText(CatalogPath, CatalogTemplate);
        }

        public static void OpenApp(JsonElement data)
        {
            if (data.ValueKind != JsonValueKind.Object ||
                !data.TryGetProperty("app", out JsonElement appElement) ||
                appElement.ValueKind != JsonValueKind.String)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "OpenApp requires data.app to contain an app ID.");
                return;
            }

            string appId = appElement.GetString() ?? String.Empty;
            if (!Regex.IsMatch(appId, @"\A[a-z0-9][a-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "OpenApp rejected an invalid app ID.");
                return;
            }

            try
            {
                EnsureCatalogExists();

                var info = new FileInfo(CatalogPath);
                if (!info.Exists || info.Length > 1024 * 1024)
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", "OpenApp rejected: apps.json is missing or larger than 1 MiB.");
                    return;
                }

                AppCatalog? catalog = JsonSerializer.Deserialize<AppCatalog>(
                    File.ReadAllText(CatalogPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                AppDefinition? app = catalog?.Apps?.FirstOrDefault(entry =>
                    entry is not null &&
                    entry.Enabled &&
                    String.Equals(entry.Id, appId, StringComparison.OrdinalIgnoreCase));

                if (app is null)
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"App ID '{appId}' was not found or is disabled in apps.json.");
                    return;
                }

                if (!TryResolveExecutable(app.Path, out string executable))
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"OpenApp rejected invalid executable path for '{appId}'.");
                    return;
                }

                string displayName = String.IsNullOrWhiteSpace(app.Name) ? app.Id : app.Name.Trim();
                if (Frontend.ShowMessageBox(
                    $"A Roblox experience requested to open '{displayName}'.\n\nApplication: {executable}\n\nThe application was registered in your local apps.json file. Open it?",
                    MessageBoxImage.Warning,
                    MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"User declined OpenApp for '{appId}'.");
                    return;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = executable,
                    UseShellExecute = true
                });

                App.Logger.WriteLine("BloxstrapRpcReader", $"Opened locally registered app '{appId}'.");
            }
            catch (JsonException ex)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Could not parse apps.json: {ex.Message}");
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

        private static bool TryResolveExecutable(string? configuredPath, out string executable)
        {
            executable = String.Empty;

            if (String.IsNullOrWhiteSpace(configuredPath))
                return false;

            string path = configuredPath.Trim();
            if (!String.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
                return false;

            if (Path.IsPathRooted(path))
            {
                string fullPath = Path.GetFullPath(path);
                if (!File.Exists(fullPath))
                    return false;

                executable = fullPath;
                return true;
            }

            // A non-rooted entry must be a bare executable name. No relative folders or arguments.
            if (!String.Equals(Path.GetFileName(path), path, StringComparison.Ordinal) ||
                path.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !Regex.IsMatch(path, @"\A[A-Za-z0-9_.-]+\.exe\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return false;

            executable = path;
            return true;
        }

        private sealed class AppCatalog
        {
            public System.Collections.Generic.List<AppDefinition> Apps { get; set; } = new();
        }

        private sealed class AppDefinition
        {
            public string Id { get; set; } = String.Empty;
            public string Name { get; set; } = String.Empty;
            public string Path { get; set; } = String.Empty;
            public bool Enabled { get; set; }
        }
    }
}
