using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace Bloxstrap.RobloxInterfaces
{
    /// <summary>
    /// Plays only locally registered sound files from the Corestrap DesktopActions folder.
    /// Roblox messages can select a sound ID, but cannot provide a path or URL.
    /// </summary>
    public static class DesktopAudioManager
    {
        private static readonly Dictionary<string, Playback> Players = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Random Random = new();

        private static string DesktopActionsDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Corestrap",
            "DesktopActions");

        private static string AudioDirectory => Path.Combine(DesktopActionsDirectory, "Audio");
        private static string CatalogPath => Path.Combine(DesktopActionsDirectory, "sounds.json");

        private const string CatalogTemplate = @"{
  ""sounds"": [
    {
      ""id"": ""example-ambience"",
      ""fileName"": ""example-ambience.mp3"",
      ""group"": ""ambience"",
      ""enabled"": false
    },
    {
      ""id"": ""example-voice"",
      ""fileName"": ""example-voice.wav"",
      ""group"": ""voice"",
      ""enabled"": false
    }
  ]
}
";

        private const string Readme = @"CORESTRAP SOUND CATALOG

Place local audio files in the Audio folder, then register them in sounds.json.
Supported formats: MP3, WAV, OGG and FLAC. Maximum file size: 30 MiB.

Each entry:
- id: lowercase letters, numbers, hyphens and underscores
- fileName: simple file name located directly inside the Audio folder
- group: optional category used by PlayRandomSound
- enabled: must be true before Roblox can request the sound

Roblox can send only a sound ID. It cannot provide a path, URL or file name.
Audio is played by Corestrap and is stopped when Roblox/Corestrap effects are restored.

Example:
send(""PlayAudio"", { sound = ""example-ambience"", channel = ""ambience"", loop = true, volume = 0.35 })
send(""PlayVoiceLine"", { sound = ""example-voice"", volume = 0.9 })
send(""PlayRandomSound"", { group = ""stingers"", channel = ""sfx"" })
send(""AudioFade"", { channel = ""ambience"", volume = 0, durationMs = 1800 })
send(""StopAudio"", { channel = ""ambience"" })
";

        public static void EnsureCatalogExists()
        {
            Directory.CreateDirectory(AudioDirectory);
            if (!File.Exists(CatalogPath))
                File.WriteAllText(CatalogPath, CatalogTemplate);

            string readmePath = Path.Combine(DesktopActionsDirectory, "SOUNDS_README.txt");
            if (!File.Exists(readmePath))
                File.WriteAllText(readmePath, Readme);
        }

        public static void Play(JsonElement data)
        {
            PlayInternal(data, null);
        }

        public static void PlayVoiceLine(JsonElement data)
        {
            PlayInternal(data, "voice");
        }

        private static void PlayInternal(JsonElement data, string? forcedChannel)
        {
            if (!TryGetString(data, "sound", out string soundId) &&
                !TryGetString(data, "asset", out soundId))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "PlayAudio requires data.sound to contain a sound ID.");
                return;
            }

            string channel = forcedChannel ?? (TryGetString(data, "channel", out string requestedChannel)
                ? requestedChannel
                : "default");

            if (!Regex.IsMatch(channel, @"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,31}\z", RegexOptions.CultureInvariant))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "Audio request rejected an invalid channel name.");
                return;
            }

            if (!TryResolveSound(soundId, out string path))
                return;

            double volume = TryGetDouble(data, "volume", out double requestedVolume)
                ? Math.Clamp(requestedVolume, 0d, 1d)
                : 0.8d;

            bool loop = data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty("loop", out JsonElement loopElement) &&
                loopElement.ValueKind == JsonValueKind.True;

            int fadeInMs = TryGetInt(data, "fadeInMs", out int requestedFade)
                ? Math.Clamp(requestedFade, 0, 5000)
                : 0;

            try
            {
                Stop(channel);

                if (Players.Count >= 8)
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", "Audio request rejected because the eight-channel limit was reached.");
                    return;
                }

                var player = new MediaPlayer();
                var playback = new Playback
                {
                    Player = player,
                    Loop = loop
                };

                Players[channel] = playback;
                player.MediaOpened += (_, _) =>
                {
                    if (!Players.ContainsKey(channel))
                        return;

                    player.Volume = fadeInMs > 0 ? 0d : volume;
                    player.Play();

                    if (fadeInMs > 0)
                        StartFade(channel, volume, fadeInMs);
                };

                player.MediaEnded += (_, _) =>
                {
                    if (loop && Players.ContainsKey(channel))
                    {
                        player.Position = TimeSpan.Zero;
                        player.Play();
                    }
                    else
                    {
                        Stop(channel);
                    }
                };

                player.MediaFailed += (_, args) =>
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Could not play sound '{soundId}': {args.ErrorException?.Message}");
                    Stop(channel);
                };

                player.Open(new Uri(path, UriKind.Absolute));
                App.Logger.WriteLine("BloxstrapRpcReader", $"Playing registered sound '{soundId}' on channel '{channel}'.");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is ArgumentException)
            {
                App.Logger.WriteException("BloxstrapRpcReader", ex);
                Stop(channel);
            }
        }

        public static void PlayRandom(JsonElement data)
        {
            try
            {
                EnsureCatalogExists();
                SoundCatalog? catalog = ReadCatalog();
                IEnumerable<SoundDefinition> sounds = catalog?.Sounds?.Where(sound =>
                    sound is not null && sound.Enabled && IsSafeSoundDefinition(sound)) ?? Enumerable.Empty<SoundDefinition>();

                if (TryGetString(data, "group", out string group))
                    sounds = sounds.Where(sound => String.Equals(sound.Group, group, StringComparison.OrdinalIgnoreCase));

                SoundDefinition[] choices = sounds.ToArray();
                if (choices.Length == 0)
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", "PlayRandomSound found no enabled sounds matching the requested group.");
                    return;
                }

                SoundDefinition selected = choices[Random.Next(choices.Length)];
                using JsonDocument request = JsonDocument.Parse(JsonSerializer.Serialize(new
                {
                    sound = selected.Id,
                    channel = TryGetString(data, "channel", out string channel) ? channel : "sfx",
                    volume = TryGetDouble(data, "volume", out double volume) ? Math.Clamp(volume, 0d, 1d) : 0.8d,
                    loop = false
                }));
                Play(request.RootElement);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                App.Logger.WriteException("BloxstrapRpcReader", ex);
            }
        }

        public static void SetVolume(JsonElement data)
        {
            if (!TryGetDouble(data, "volume", out double requestedVolume))
                return;

            double volume = Math.Clamp(requestedVolume, 0d, 1d);
            if (TryGetString(data, "channel", out string channel))
            {
                if (Players.TryGetValue(channel, out Playback? playback))
                    playback.Player.Volume = volume;
                return;
            }

            foreach (Playback playback in Players.Values)
                playback.Player.Volume = volume;
        }

        public static void Fade(JsonElement data)
        {
            if (!TryGetDouble(data, "volume", out double requestedVolume))
                return;

            int durationMs = TryGetInt(data, "durationMs", out int requestedDuration)
                ? Math.Clamp(requestedDuration, 100, 10000)
                : 1000;

            double target = Math.Clamp(requestedVolume, 0d, 1d);

            if (TryGetString(data, "channel", out string channel))
            {
                StartFade(channel, target, durationMs);
                return;
            }

            foreach (string key in Players.Keys.ToArray())
                StartFade(key, target, durationMs);
        }

        public static void Stop(JsonElement data)
        {
            if (TryGetString(data, "channel", out string channel))
            {
                Stop(channel);
                return;
            }

            StopAll();
        }

        public static void StopAll()
        {
            foreach (string channel in Players.Keys.ToArray())
                Stop(channel);
        }

        private static void Stop(string channel)
        {
            if (!Players.TryGetValue(channel, out Playback? playback))
                return;

            Players.Remove(channel);
            playback.FadeTimer?.Stop();

            try
            {
                playback.Player.Stop();
                playback.Player.Close();
            }
            catch (InvalidOperationException)
            {
            }
        }

        private static void StartFade(string channel, double target, int durationMs)
        {
            if (!Players.TryGetValue(channel, out Playback? playback))
                return;

            playback.FadeTimer?.Stop();
            double start = playback.Player.Volume;
            DateTime started = DateTime.UtcNow;

            var timer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(40)
            };

            timer.Tick += (_, _) =>
            {
                if (!Players.ContainsKey(channel))
                {
                    timer.Stop();
                    return;
                }

                double progress = Math.Clamp((DateTime.UtcNow - started).TotalMilliseconds / durationMs, 0d, 1d);
                playback.Player.Volume = start + ((target - start) * progress);

                if (progress >= 1d)
                {
                    timer.Stop();
                    if (ReferenceEquals(playback.FadeTimer, timer))
                        playback.FadeTimer = null;
                }
            };

            playback.FadeTimer = timer;
            timer.Start();
        }

        private static bool TryResolveSound(string soundId, out string path)
        {
            path = String.Empty;

            if (String.IsNullOrWhiteSpace(soundId) ||
                !Regex.IsMatch(soundId, @"\A[a-z0-9][a-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant))
                return false;

            try
            {
                EnsureCatalogExists();
                SoundDefinition? sound = ReadCatalog()?.Sounds?.FirstOrDefault(entry =>
                    entry is not null &&
                    entry.Enabled &&
                    String.Equals(entry.Id, soundId, StringComparison.OrdinalIgnoreCase));

                if (sound is null || !IsSafeSoundDefinition(sound))
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Sound ID '{soundId}' was not found or is disabled in sounds.json.");
                    return false;
                }

                string candidate = Path.GetFullPath(Path.Combine(AudioDirectory, sound.FileName));
                string expectedPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AudioDirectory)) + Path.DirectorySeparatorChar;
                if (!candidate.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(candidate))
                    return false;

                var file = new FileInfo(candidate);
                if (file.Length <= 0 || file.Length > 30L * 1024 * 1024)
                    return false;

                path = candidate;
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Could not resolve sound '{soundId}': {ex.Message}");
                return false;
            }
        }

        private static bool IsSafeSoundDefinition(SoundDefinition sound)
        {
            if (String.IsNullOrWhiteSpace(sound.Id) ||
                !Regex.IsMatch(sound.Id, @"\A[a-z0-9][a-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant) ||
                String.IsNullOrWhiteSpace(sound.FileName) ||
                !String.Equals(Path.GetFileName(sound.FileName), sound.FileName, StringComparison.Ordinal) ||
                sound.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return false;

            string extension = Path.GetExtension(sound.FileName);
            return new[] { ".mp3", ".wav", ".ogg", ".flac" }.Contains(extension, StringComparer.OrdinalIgnoreCase);
        }

        private static SoundCatalog? ReadCatalog()
        {
            var info = new FileInfo(CatalogPath);
            if (!info.Exists || info.Length > 1024 * 1024)
                return null;

            return JsonSerializer.Deserialize<SoundCatalog>(
                File.ReadAllText(CatalogPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }

        private static bool TryGetString(JsonElement data, string name, out string value)
        {
            value = String.Empty;
            return data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty(name, out JsonElement element) &&
                element.ValueKind == JsonValueKind.String &&
                (value = element.GetString() ?? String.Empty).Length > 0;
        }

        private static bool TryGetInt(JsonElement data, string name, out int value)
        {
            value = 0;
            return data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty(name, out JsonElement element) &&
                element.ValueKind == JsonValueKind.Number &&
                element.TryGetInt32(out value);
        }

        private static bool TryGetDouble(JsonElement data, string name, out double value)
        {
            value = 0;
            return data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty(name, out JsonElement element) &&
                element.ValueKind == JsonValueKind.Number &&
                element.TryGetDouble(out value) &&
                !Double.IsNaN(value) &&
                !Double.IsInfinity(value);
        }

        private sealed class Playback
        {
            public MediaPlayer Player { get; set; } = null!;
            public bool Loop { get; set; }
            public System.Windows.Threading.DispatcherTimer? FadeTimer { get; set; }
        }

        private sealed class SoundCatalog
        {
            public List<SoundDefinition> Sounds { get; set; } = new();
        }

        private sealed class SoundDefinition
        {
            public string Id { get; set; } = String.Empty;
            public string FileName { get; set; } = String.Empty;
            public string Group { get; set; } = String.Empty;
            public bool Enabled { get; set; }
        }
    }
}
