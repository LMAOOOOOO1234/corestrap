using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bloxstrap.RobloxInterfaces
{
    /// <summary>
    /// Resolves locally-authored action presets. Roblox can request an action ID,
    /// but cannot supply a command, process path, URL, or destination path.
    /// </summary>
    public static class CustomActionManager
    {
        private static string DesktopActionsDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Corestrap",
            "DesktopActions");

        private static string CatalogPath => Path.Combine(DesktopActionsDirectory, "actions.json");

        private const string CatalogTemplate = @"{
  ""actions"": [
    {
      ""id"": ""window_shake"",
      ""name"": ""Shake Roblox window"",
      ""command"": ""EditRobloxWindow"",
      ""data"": {
        ""shake"": true,
        ""shakeDurationMs"": 700,
        ""shakeIntensity"": 5
      },
      ""enabled"": false
    },
    {
      ""id"": ""open_notepad"",
      ""name"": ""Open Notepad"",
      ""command"": ""OpenApp"",
      ""data"": {
        ""app"": ""notepad""
      },
      ""enabled"": false
    },
    {
      ""id"": ""example_horror_sequence"",
      ""name"": ""Example horror sequence"",
      ""steps"": [
        {
          ""command"": ""ShowOverlay"",
          ""data"": {
            ""title"": ""SIGNAL LOST"",
            ""message"": ""Do not adjust your screen."",
            ""durationMs"": 4500,
            ""flicker"": true,
            ""scanlines"": true
          },
          ""delayMs"": 0
        },
        {
          ""command"": ""PlayRandomSound"",
          ""data"": {
            ""group"": ""stingers"",
            ""channel"": ""sfx"",
            ""volume"": 0.8
          },
          ""delayMs"": 500
        },
        {
          ""command"": ""TypeText"",
          ""data"": {
            ""text"": ""connection terminated..."",
            ""charactersPerSecond"": 28,
            ""durationMs"": 12000
          },
          ""delayMs"": 900
        }
      ],
      ""enabled"": false
    }
  ]
}
";

        private const string Readme = @"CORESTRAP CUSTOM ACTIONS

Edit actions.json to create action IDs for your Roblox experience.

Each action has:
- id: lowercase letters, numbers, hyphens or underscores; this is the ID sent by Roblox
- name: local description
- command: one supported Corestrap command (for a single-step action)
- data: the normal data object for that command
- steps: optional ordered list for a sequence; use steps instead of command/data
- enabled: must be true before the action can be requested

Sequences:
- 1 to 24 steps, each with command, data object and optional delayMs (0 to 10,000)
- maximum sequence runtime is 2 minutes
- sequences can only use local audio and visual effects; they cannot launch apps or download files
- Roblox requests an action ID only; it cannot provide steps or command data

Supported commands:
- OpenApp
- SetWallpaper
- StopAnimatedWallpaper
- DownloadWallpaper
- DownloadAndOpenImage
- DownloadAndOpenVideo
- DownloadAndOpenText
- DownloadAndOpenAudio
- DownloadInstaller
- DownloadAsset
- CreateTextFile
- CreatePngFile
- EditRobloxWindow
- SetWindow
- SetWindowTitle
- SetWindowTransparency
- SetWindowBorderless
- ResetWindow
- OpenNotepad
- OpenCalculator
- OpenOutputFolder
- PlayAudio
- PlayVoiceLine
- PlayRandomSound
- StopAudio
- SetVolume
- AudioFade
- ShowOverlay
- ShowFakeCrashScreen (simulated screen, not a real Windows crash)
- ShowErrorDialog
- ShowNotification
- TypeText
- ShowImage
- PlayVideo
- PauseVideo
- ResumeVideo
- SetVideoVolume
- StopVideo
- GenerateDeadImage
- RunCustomAction (requests an enabled local action preset)
- CancelActionSequence
- RestoreEffects

Audio commands use IDs from sounds.json. Sound files must be placed in the local Audio folder.
RestoreEffects stops Corestrap audio, animated wallpaper and restores the Roblox window state.

Example:
{
  ""id"": ""shake"",
  ""name"": ""Shake the Roblox window"",
  ""command"": ""EditRobloxWindow"",
  ""data"": {
    ""shake"": true,
    ""shakeDurationMs"": 800,
    ""shakeIntensity"": 6
  },
  ""enabled"": true
}

Action sequence example:
{
  ""id"": ""death_sequence"",
  ""name"": ""Death sequence"",
  ""steps"": [
    {
      ""command"": ""ShowOverlay"",
      ""data"": { ""title"": ""SIGNAL LOST"", ""message"": ""NO RESPONSE"", ""durationMs"": 5000, ""flicker"": true, ""scanlines"": true },
      ""delayMs"": 0
    },
    {
      ""command"": ""PlayRandomSound"",
      ""data"": { ""group"": ""stingers"", ""channel"": ""sfx"", ""volume"": 0.8 },
      ""delayMs"": 400
    },
    {
      ""command"": ""TypeText"",
      ""data"": { ""text"": ""connection terminated..."", ""charactersPerSecond"": 28 },
      ""delayMs"": 900
    }
  ],
  ""enabled"": true
}

Start it in Roblox:
send(""RunCustomAction"", { id = ""death_sequence"" })
Cancel it:
send(""CancelActionSequence"", {})

Roblox only sends the action ID:
send(""RunCustomAction"", { id = ""shake"" })

The action definitions, app paths, URLs, file names and data are read from local files.
Do not enable actions you do not recognise. Actions that launch applications or change
the desktop may display a Corestrap confirmation. EditRobloxWindow is subject to the
separate Roblox window-control permission.
";

        private static readonly HashSet<string> AllowedCommands = new(StringComparer.Ordinal)
        {
            "OpenApp",
            "SetWallpaper",
            "StopAnimatedWallpaper",
            "DownloadWallpaper",
            "DownloadAndOpenImage",
            "DownloadAndOpenVideo",
            "DownloadAndOpenText",
            "DownloadAndOpenAudio",
            "DownloadInstaller",
            "DownloadAsset",
            "CreateTextFile",
            "CreatePngFile",
            "EditRobloxWindow",
            "SetWindow",
            "SetWindowTitle",
            "SetWindowTransparency",
            "SetWindowBorderless",
            "ResetWindow",
            "OpenNotepad",
            "OpenCalculator",
            "OpenOutputFolder",
            "PlayAudio",
            "PlayVoiceLine",
            "PlayRandomSound",
            "StopAudio",
            "SetVolume",
            "AudioFade",
            "ShowOverlay",
            "ShowFakeCrashScreen",
            "ShowErrorDialog",
            "ShowNotification",
            "TypeText",
            "ShowImage",
            "PlayVideo",
            "PauseVideo",
            "ResumeVideo",
            "SetVideoVolume",
            "StopVideo",
            "GenerateDeadImage",
            "RestoreEffects"
        };

        // Action sequences deliberately exclude application launching and downloads.
        private static readonly HashSet<string> SequenceCommands = new(StringComparer.Ordinal)
        {
            "PlayAudio",
            "PlayVoiceLine",
            "PlayRandomSound",
            "StopAudio",
            "SetVolume",
            "AudioFade",
            "ShowOverlay",
            "ShowFakeCrashScreen",
            "ShowErrorDialog",
            "ShowNotification",
            "TypeText",
            "ShowImage",
            "PlayVideo",
            "PauseVideo",
            "ResumeVideo",
            "SetVideoVolume",
            "StopVideo",
            "GenerateDeadImage"
        };

        public static bool IsSequenceCommandAllowed(string command)
        {
            return SequenceCommands.Contains(command);
        }

        public static void EnsureCatalogExists()
        {
            Directory.CreateDirectory(DesktopActionsDirectory);

            if (!File.Exists(CatalogPath))
                File.WriteAllText(CatalogPath, CatalogTemplate);

            string readmePath = Path.Combine(DesktopActionsDirectory, "CUSTOM_ACTIONS_README.txt");
            if (!File.Exists(readmePath))
                File.WriteAllText(readmePath, Readme);
        }

        public static bool TryResolveAction(string actionId, out string command, out JsonElement data)
        {
            command = String.Empty;
            data = default;

            if (String.IsNullOrWhiteSpace(actionId) ||
                !Regex.IsMatch(actionId, @"\A[a-z0-9][a-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant))
                return false;

            try
            {
                EnsureCatalogExists();

                var info = new FileInfo(CatalogPath);
                if (!info.Exists || info.Length > 1024 * 1024)
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", "Custom action catalog is missing or larger than 1 MiB.");
                    return false;
                }

                ActionCatalog? catalog = JsonSerializer.Deserialize<ActionCatalog>(
                    File.ReadAllText(CatalogPath),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                CustomActionDefinition? action = catalog?.Actions?.FirstOrDefault(entry =>
                    entry is not null &&
                    entry.Enabled &&
                    String.Equals(entry.Id, actionId, StringComparison.OrdinalIgnoreCase));

                if (action is null)
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Custom action '{actionId}' was not found or is disabled in actions.json.");
                    return false;
                }

                if (action.Steps is { Count: > 0 })
                {
                    if (action.Steps.Count > 24 ||
                        action.Steps.Any(step => step is null || !SequenceCommands.Contains(step.Command) || step.Data.ValueKind != JsonValueKind.Object))
                    {
                        App.Logger.WriteLine("BloxstrapRpcReader", $"Custom action '{actionId}' contains an invalid sequence.");
                        return false;
                    }

                    command = "RunActionSequence";
                    using JsonDocument stepsDocument = JsonDocument.Parse(JsonSerializer.Serialize(
                        action.Steps,
                        new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
                    data = stepsDocument.RootElement.Clone();
                    return true;
                }

                if (!AllowedCommands.Contains(action.Command))
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Custom action '{actionId}' uses an unsupported command.");
                    return false;
                }

                command = action.Command;
                if (action.Data.ValueKind == JsonValueKind.Undefined)
                {
                    using JsonDocument emptyData = JsonDocument.Parse("{}");
                    data = emptyData.RootElement.Clone();
                }
                else
                {
                    data = action.Data.Clone();
                }

                return true;
            }
            catch (JsonException ex)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Could not parse actions.json: {ex.Message}");
                return false;
            }
            catch (IOException ex)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Could not read actions.json: {ex.Message}");
                return false;
            }
            catch (UnauthorizedAccessException ex)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Could not read actions.json: {ex.Message}");
                return false;
            }
        }

        private sealed class ActionCatalog
        {
            public List<CustomActionDefinition> Actions { get; set; } = new();
        }

        private sealed class CustomActionDefinition
        {
            public string Id { get; set; } = String.Empty;
            public string Name { get; set; } = String.Empty;
            public string Command { get; set; } = String.Empty;
            public JsonElement Data { get; set; }
            public List<CustomActionStep>? Steps { get; set; }
            public bool Enabled { get; set; }
        }

        private sealed class CustomActionStep
        {
            public string Command { get; set; } = String.Empty;
            public JsonElement Data { get; set; }
            public int DelayMs { get; set; }
        }
    }
}
