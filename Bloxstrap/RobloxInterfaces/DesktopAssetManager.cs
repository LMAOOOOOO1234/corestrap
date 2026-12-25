using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Bloxstrap.RobloxInterfaces
{
    /// <summary>
    /// Downloads only locally catalogued assets. Roblox messages can select an ID,
    /// but cannot supply a URL, destination path, or arbitrary executable.
    /// </summary>
    public static class DesktopAssetManager
    {
        private const long MaxWallpaperBytes = 25L * 1024 * 1024;
        private const long MaxVideoBytes = 95L * 1024 * 1024;
        private const long MaxImageBytes = 25L * 1024 * 1024;
        private const long MaxAudioBytes = 30L * 1024 * 1024;
        private const long MaxTextBytes = 1024L * 1024;
        private const long MaxInstallerBytes = 100L * 1024 * 1024;
        private const long MaxFileBytes = 100L * 1024 * 1024;

        private static readonly SemaphoreSlim AssetActionSemaphore = new(1, 1);

        private static string DesktopActionsDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Corestrap",
            "DesktopActions");

        private static string CatalogPath => Path.Combine(DesktopActionsDirectory, "assets.json");

        private const string CatalogTemplate = @"{
  ""assets"": [
    {
      ""id"": ""example-wallpaper"",
      ""type"": ""wallpaper"",
      ""fileName"": ""example-wallpaper.png"",
      ""url"": ""https://example.com/example-wallpaper.png"",
      ""sha256"": """",
      ""enabled"": false
    },
    {
      ""id"": ""example-image"",
      ""type"": ""image"",
      ""fileName"": ""example-image.png"",
      ""url"": ""https://example.com/example-image.png"",
      ""sha256"": """",
      ""enabled"": false
    },
    {
      ""id"": ""example-video"",
      ""type"": ""video"",
      ""fileName"": ""example-video.mp4"",
      ""url"": ""https://example.com/example-video.mp4"",
      ""sha256"": """",
      ""enabled"": false
    },
    {
      ""id"": ""example-text"",
      ""type"": ""text"",
      ""fileName"": ""example-text.txt"",
      ""url"": ""https://example.com/example-text.txt"",
      ""sha256"": """",
      ""enabled"": false
    },
    {
      ""id"": ""example-audio"",
      ""type"": ""audio"",
      ""fileName"": ""example-audio.mp3"",
      ""url"": ""https://example.com/example-audio.mp3"",
      ""sha256"": """",
      ""enabled"": false
    },
    {
      ""id"": ""example-installer-exe"",
      ""type"": ""installer"",
      ""fileName"": ""example-installer.exe"",
      ""url"": ""https://example.com/example-installer.exe"",
      ""sha256"": """",
      ""enabled"": false
    },
    {
      ""id"": ""example-installer-msi"",
      ""type"": ""installer"",
      ""fileName"": ""example-installer.msi"",
      ""url"": ""https://example.com/example-installer.msi"",
      ""sha256"": """",
      ""enabled"": false
    },
    {
      ""id"": ""example-file"",
      ""type"": ""file"",
      ""fileName"": ""example-data.json"",
      ""url"": ""https://example.com/example-data.json"",
      ""sha256"": """",
      ""enabled"": false
    }
  ]
}
";

        private const string CatalogReadme = @"CORESTRAP DESKTOP ASSET CATALOG

Edit assets.json and use direct HTTPS file URLs. The example entries are disabled.

Each entry uses:
- id: identifier sent by the Roblox experience; lowercase letters, numbers, hyphens and underscores
- type: wallpaper, image, video, text, audio, installer, or file
- fileName: a simple file name; file entries may use any extension (downloads are saved but never opened or executed)
- url: a direct HTTPS URL to the file (redirects are not followed)
- sha256: optional 64-character SHA-256 checksum; when provided, it is verified after download
- enabled: set to true to allow the ID to be requested

Asset types and limits:
- wallpaper: PNG (static) or GIF (animated), up to 25 MB; applies it as the Windows wallpaper
- image: PNG, JPG, JPEG, GIF, or BMP, up to 25 MB; opens it with the default image viewer
- video: MP4, up to 95 MiB; opens it with the default video player
- text: UTF-8 TXT, up to 1 MiB; opens it with the default text editor
- audio: MP3, WAV, OGG, or FLAC, up to 30 MB; opens it with the default audio player
- installer: EXE or MSI, up to 100 MiB; requires confirmation to download and a separate confirmation to launch
- file: any file extension, up to 100 MiB; saved in Files and never opened or executed by Corestrap

Files are saved under separate Wallpapers, Images, Videos, Text, Audio, Installers, and Files folders.
Existing files are never overwritten. Media and installers are validated before use; generic file downloads are size-limited and are never opened or executed by Corestrap.
Media confirmation prompts can be disabled in Corestrap Integrations settings. Installer
confirmation is always required. Any experience in the current session can request an
enabled catalog asset.

Installer downloads always require a user confirmation, even when media confirmation is disabled.
SHA-256 is optional for installer entries; when a checksum is supplied, Corestrap verifies it.
EXE and MSI files are checked for their expected file signatures. After downloading, Corestrap
asks for a separate confirmation before launching the installer. Running installers can make
changes to your PC, so only approve files whose publisher and source you trust. Scripts and
other runnable file types are not supported.
The Roblox experience can request an ID only; it cannot provide a URL, file name, or path.

Example Roblox calls:
send(""DownloadWallpaper"", { asset = ""blue-neon"" })
send(""DownloadAndOpenImage"", { asset = ""logo"" })
send(""DownloadAndOpenVideo"", { asset = ""intro-video"" })
send(""DownloadAndOpenText"", { asset = ""readme"" })
send(""DownloadAndOpenAudio"", { asset = ""soundtrack"" })
send(""DownloadInstaller"", { asset = ""setup-exe"" })
send(""DownloadAsset"", { asset = ""custom-data-file"" })
";

        public static void EnsureCatalogExists()
        {
            Directory.CreateDirectory(DesktopActionsDirectory);

            if (!File.Exists(CatalogPath))
                File.WriteAllText(CatalogPath, CatalogTemplate);

            string readmePath = Path.Combine(DesktopActionsDirectory, "ASSET_CATALOG_README.txt");
            if (!File.Exists(readmePath))
                File.WriteAllText(readmePath, CatalogReadme);
        }

        public static async Task HandleRequestAsync(string command, JsonElement data)
        {
            if (!await AssetActionSemaphore.WaitAsync(0).ConfigureAwait(true))
            {
                App.Logger.WriteLine("BloxstrapRpcReader", "Ignored an asset request because another asset download is already running.");
                return;
            }

            try
            {
                if (!TryGetAssetId(data, out string assetId))
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"{command} requires data.asset to contain an asset ID.");
                    return;
                }

                EnsureCatalogExists();

                AssetDefinition? asset = LoadAsset(assetId);
                if (asset is null)
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Asset ID '{assetId}' was not found or is disabled in assets.json.");
                    return;
                }

                string expectedType = command switch
                {
                    "DownloadWallpaper" => "wallpaper",
                    "DownloadAndOpenImage" => "image",
                    "DownloadAndOpenVideo" => "video",
                    "DownloadAndOpenText" => "text",
                    "DownloadAndOpenAudio" => "audio",
                    "DownloadInstaller" => "installer",
                    "DownloadAsset" => "file",
                    _ => String.Empty
                };

                if (String.IsNullOrEmpty(expectedType) ||
                    !String.Equals(asset.Type, expectedType, StringComparison.OrdinalIgnoreCase))
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Asset ID '{assetId}' does not match the requested asset type.");
                    return;
                }

                if (!TryValidateAsset(asset, out Uri? uri, out string extension, out string? validationError))
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Rejected asset '{assetId}': {validationError}");
                    return;
                }

                string directoryName = expectedType switch
                {
                    "wallpaper" => "Wallpapers",
                    "image" => "Images",
                    "video" => "Videos",
                    "text" => "Text",
                    "audio" => "Audio",
                    "installer" => "Installers",
                    "file" => "Files",
                    _ => throw new InvalidOperationException("Unsupported asset type.")
                };

                string outputDirectory = Path.Combine(DesktopActionsDirectory, directoryName);
                string destination = Path.Combine(outputDirectory, asset.FileName);

                long maxBytes = expectedType switch
                {
                    "wallpaper" => MaxWallpaperBytes,
                    "image" => MaxImageBytes,
                    "video" => MaxVideoBytes,
                    "text" => MaxTextBytes,
                    "audio" => MaxAudioBytes,
                    "installer" => MaxInstallerBytes,
                    "file" => MaxFileBytes,
                    _ => 0
                };

                string actionText = expectedType switch
                {
                    "wallpaper" => "download and set this Windows desktop wallpaper (PNG is static; GIF is animated)",
                    "image" => "download this PNG and open it with your default image viewer",
                    "video" => "download this MP4 and open it with your default video player",
                    "text" => "download this TXT file and open it with your default text editor",
                    "audio" => "download this audio file and open it with your default audio player",
                    "installer" => "download this installer file",
                    "file" => "download this file and save it without opening or executing it",
                    _ => "download this approved asset"
                };

                bool isInstaller = expectedType == "installer";
                string checksumNote = String.IsNullOrWhiteSpace(asset.Sha256)
                    ? (isInstaller
                        ? "\n\nNo SHA-256 checksum is configured. The installer file signature will still be checked."
                        : "\n\nNo SHA-256 checksum is configured.")
                    : "\n\nA SHA-256 checksum will be verified after download.";

                // Generic files always require a prompt and are never opened or executed.
                if (isInstaller || expectedType == "file" || !App.Settings.Prop.SkipDesktopAssetConfirmation)
                {
                    if (Frontend.ShowMessageBox(
                        $"A Roblox experience requested asset '{asset.Id}'.\n\nFile: {asset.FileName}\nSource: {uri!.Host}\nMaximum size: {maxBytes / (1024 * 1024)} MB\n\nCorestrap will {actionText}.{checksumNote}\n\nContinue?",
                        MessageBoxImage.Warning,
                        MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                    {
                        App.Logger.WriteLine("BloxstrapRpcReader", $"User declined asset request '{assetId}'.");
                        return;
                    }
                }
                else
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Automatic confirmation bypass is enabled for catalog asset '{assetId}'.");
                }

                string downloadedPath = await DownloadAssetAsync(asset, uri!, expectedType, extension, destination, maxBytes).ConfigureAwait(false);

                if (expectedType == "wallpaper")
                {
                    if (String.Equals(extension, ".gif", StringComparison.OrdinalIgnoreCase))
                    {
                        AnimatedWallpaperManager.SetAnimatedWallpaper(downloadedPath);
                        App.Logger.WriteLine("BloxstrapRpcReader", $"Downloaded and applied animated wallpaper '{asset.FileName}'.");
                    }
                    else
                    {
                        AnimatedWallpaperManager.Stop();
                        if (SystemParametersInfo(20, 0, downloadedPath, 0x01 | 0x02))
                            App.Logger.WriteLine("BloxstrapRpcReader", $"Downloaded and applied wallpaper '{asset.FileName}'.");
                        else
                            App.Logger.WriteLine("BloxstrapRpcReader", $"Downloaded '{asset.FileName}', but Windows could not apply it. Win32 error: {Marshal.GetLastWin32Error()}.");
                    }
                }
                else if (expectedType == "file")
                {
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Downloaded generic file '{asset.FileName}' to '{downloadedPath}'. It was not opened or executed.");
                }
                else if (isInstaller)
                {
                    if (Frontend.ShowMessageBox(
                        $"The installer '{asset.FileName}' has been downloaded.\n\nLocation: {downloadedPath}\n\nRunning an installer can make changes to your PC. Only continue if you trust this file and its source.\n\nLaunch this installer now?",
                        MessageBoxImage.Warning,
                        MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = downloadedPath,
                            UseShellExecute = true
                        });

                        App.Logger.WriteLine("BloxstrapRpcReader", $"Launched installer '{asset.FileName}' after explicit user confirmation.");
                    }
                    else
                    {
                        App.Logger.WriteLine("BloxstrapRpcReader", $"User declined to launch installer '{asset.FileName}'. It remains in '{downloadedPath}'.");
                    }
                }
                else if (expectedType == "video")
                {
                    // Play downloaded MP4 files in Corestrap's fullscreen player so playback
                    // and audio are handled by the same MediaElement implementation.
                    using JsonDocument playRequest = JsonDocument.Parse(JsonSerializer.Serialize(new
                    {
                        fileName = asset.FileName,
                        volume = 1.0d,
                        loop = false
                    }));

                    HorrorEffectManager.PlayVideo(playRequest.RootElement);
                    App.Logger.WriteLine("BloxstrapRpcReader", $"Downloaded and started fullscreen video '{asset.FileName}'.");
                }
                else
                {
                    // Only catalogued, validated non-executable media/document types reach this point.
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = downloadedPath,
                        UseShellExecute = true
                    });

                    App.Logger.WriteLine("BloxstrapRpcReader", $"Downloaded and opened {expectedType} asset '{asset.FileName}'.");
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("BloxstrapRpcReader", ex);
            }
            finally
            {
                AssetActionSemaphore.Release();
            }
        }

        private static bool TryGetAssetId(JsonElement data, out string assetId)
        {
            assetId = String.Empty;

            return data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("asset", out JsonElement value)
                && value.ValueKind == JsonValueKind.String
                && (assetId = value.GetString() ?? String.Empty).Length > 0
                && Regex.IsMatch(assetId, @"\A[a-z0-9][a-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant);
        }

        private static AssetDefinition? LoadAsset(string assetId)
        {
            try
            {
                var info = new FileInfo(CatalogPath);
                if (!info.Exists || info.Length > 1024 * 1024)
                    return null;

                string json = File.ReadAllText(CatalogPath);
                var catalog = JsonSerializer.Deserialize<AssetCatalog>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                return catalog?.Assets?.FirstOrDefault(asset =>
                    asset is not null &&
                    asset.Enabled &&
                    String.Equals(asset.Id, assetId, StringComparison.OrdinalIgnoreCase));
            }
            catch (JsonException ex)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Could not parse assets.json: {ex.Message}");
                return null;
            }
            catch (IOException ex)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Could not read assets.json: {ex.Message}");
                return null;
            }
            catch (UnauthorizedAccessException ex)
            {
                App.Logger.WriteLine("BloxstrapRpcReader", $"Could not read assets.json: {ex.Message}");
                return null;
            }
        }

        private static bool TryValidateAsset(AssetDefinition asset, out Uri? uri, out string extension, out string? error)
        {
            uri = null;
            extension = String.Empty;
            error = null;

            if (String.IsNullOrWhiteSpace(asset.Id) ||
                !Regex.IsMatch(asset.Id, @"\A[a-z0-9][a-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant))
            {
                error = "invalid asset ID";
                return false;
            }

            string type = asset.Type?.Trim().ToLowerInvariant() ?? String.Empty;
            string requestedExtension = Path.GetExtension(asset.FileName ?? String.Empty).ToLowerInvariant();
            extension = type switch
            {
                "wallpaper" when new[] { ".png", ".gif" }.Contains(requestedExtension) => requestedExtension,
                "image" when new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp" }.Contains(requestedExtension) => requestedExtension,
                "file" when requestedExtension.Length == 0 || Regex.IsMatch(requestedExtension, @"\A\.[a-z0-9]{1,16}\z", RegexOptions.CultureInvariant) => requestedExtension,
                "video" => ".mp4",
                "text" => ".txt",
                "audio" when new[] { ".mp3", ".wav", ".ogg", ".flac" }.Contains(requestedExtension) => requestedExtension,
                "installer" when new[] { ".exe", ".msi" }.Contains(requestedExtension) => requestedExtension,
                _ => String.Empty
            };

            if (String.IsNullOrEmpty(extension) && type != "file")
            {
                error = "type must be wallpaper, image, video, text, audio, installer (.exe/.msi), or file";
                return false;
            }

            if (String.IsNullOrWhiteSpace(asset.FileName) ||
                !String.Equals(Path.GetFileName(asset.FileName), asset.FileName, StringComparison.Ordinal) ||
                asset.FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !asset.FileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ||
                asset.FileName.Length > 96 ||
                asset.FileName == "." ||
                asset.FileName == "..")
            {
                error = $"fileName must be a simple {extension} file name";
                return false;
            }

            if (!Uri.TryCreate(asset.Url, UriKind.Absolute, out uri) ||
                uri.Scheme != Uri.UriSchemeHttps ||
                !String.IsNullOrEmpty(uri.UserInfo) ||
                !String.IsNullOrEmpty(uri.Fragment) ||
                uri.IsLoopback ||
                System.Net.IPAddress.TryParse(uri.Host, out _))
            {
                error = "url must be a direct HTTPS URL with no credentials or fragment";
                return false;
            }

            if (!String.IsNullOrWhiteSpace(asset.Sha256) &&
                !Regex.IsMatch(asset.Sha256, @"\A[0-9a-fA-F]{64}\z", RegexOptions.CultureInvariant))
            {
                error = "sha256 must be empty or exactly 64 hexadecimal characters";
                return false;
            }

            return true;
        }

        private static async Task<string> DownloadAssetAsync(
            AssetDefinition asset,
            Uri uri,
            string type,
            string extension,
            string destination,
            long maxBytes)
        {
            string outputDirectory = Path.GetDirectoryName(destination)!;
            Directory.CreateDirectory(outputDirectory);

            if (File.Exists(destination))
            {
                if (!ValidateAssetFile(destination, type, asset.Sha256))
                    throw new IOException($"'{asset.FileName}' already exists but failed validation. Remove or rename it before retrying.");

                App.Logger.WriteLine("BloxstrapRpcReader", $"Reusing previously downloaded asset '{asset.FileName}'.");
                return destination;
            }

            string temporaryPath = destination + "." + Guid.NewGuid().ToString("N") + ".download";

            try
            {
                using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                using var handler = new HttpClientHandler
                {
                    AllowAutoRedirect = false,
                    AutomaticDecompression = DecompressionMethods.None
                };
                using var client = new HttpClient(handler)
                {
                    Timeout = Timeout.InfiniteTimeSpan
                };
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation.Token).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                    throw new IOException($"Asset server returned HTTP {(int)response.StatusCode}. Redirects are not followed; use a direct HTTPS file URL.");

                if (response.Content.Headers.ContentLength is long contentLength && contentLength > maxBytes)
                    throw new IOException($"Asset is larger than the {maxBytes / (1024 * 1024)} MB limit.");

                using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var output = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

                byte[] buffer = new byte[81920];
                long totalBytes = 0;
                int bytesRead;

                while ((bytesRead = await input.ReadAsync(buffer, 0, buffer.Length, cancellation.Token).ConfigureAwait(false)) > 0)
                {
                    totalBytes += bytesRead;
                    if (totalBytes > maxBytes)
                        throw new IOException($"Asset exceeded the {maxBytes / (1024 * 1024)} MB download limit.");

                    hash.AppendData(buffer, 0, bytesRead);
                    await output.WriteAsync(buffer, 0, bytesRead, cancellation.Token).ConfigureAwait(false);
                }

                await output.FlushAsync(cancellation.Token).ConfigureAwait(false);

                // Close the exclusive output stream before reopening the file for validation.
                // The stream uses FileShare.None, so validation cannot read it while it remains open.
                output.Dispose();

                string actualHash = BitConverter.ToString(hash.GetHashAndReset()).Replace("-", String.Empty);

                if (!String.IsNullOrWhiteSpace(asset.Sha256) &&
                    !String.Equals(actualHash, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Downloaded file SHA-256 did not match the catalog.");

                if (!ValidateAssetFile(temporaryPath, type, null))
                    throw new InvalidDataException($"Downloaded file is not a valid {extension} asset.");

                File.Move(temporaryPath, destination);
                return destination;
            }
            finally
            {
                try
                {
                    if (File.Exists(temporaryPath))
                        File.Delete(temporaryPath);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        private static bool ValidateAssetFile(string path, string type, string? expectedSha256)
        {
            try
            {
                if (!File.Exists(path))
                    return false;

                var fileInfo = new FileInfo(path);
                if (type == "text" && (fileInfo.Length == 0 || fileInfo.Length > MaxTextBytes))
                    return false;

                if (!String.IsNullOrWhiteSpace(expectedSha256))
                {
                    using var hashStream = File.OpenRead(path);
                    using var sha = SHA256.Create();
                    string actualHash = BitConverter.ToString(sha.ComputeHash(hashStream)).Replace("-", String.Empty);

                    if (!String.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                        return false;
                }

                if (type == "file")
                    return fileInfo.Length > 0 && fileInfo.Length <= MaxFileBytes;

                if (type == "wallpaper" || type == "image")
                {
                    using var stream = File.OpenRead(path);

                    if (type == "wallpaper")
                    {
                        string extension = Path.GetExtension(path).ToLowerInvariant();

                        if (extension == ".png")
                        {
                            byte[] signature = new byte[8];
                            if (stream.Read(signature, 0, signature.Length) != signature.Length ||
                                !signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                                return false;
                        }
                        else if (extension == ".gif")
                        {
                            byte[] signature = new byte[6];
                            if (stream.Read(signature, 0, signature.Length) != signature.Length)
                                return false;

                            string gifSignature = Encoding.ASCII.GetString(signature);
                            if (gifSignature != "GIF87a" && gifSignature != "GIF89a")
                                return false;
                        }
                        else
                        {
                            return false;
                        }

                        stream.Position = 0;
                    }

                    var decoder = BitmapDecoder.Create(
                        stream,
                        BitmapCreateOptions.PreservePixelFormat,
                        BitmapCacheOption.OnLoad);

                    if (decoder.Frames.Count == 0)
                        return false;

                    BitmapFrame frame = decoder.Frames[0];
                    return frame.PixelWidth > 0 &&
                        frame.PixelHeight > 0 &&
                        (long)frame.PixelWidth * frame.PixelHeight <= 20000000;
                }

                if (type == "video")
                {
                    using var stream = File.OpenRead(path);
                    if (stream.Length < 12)
                        return false;

                    byte[] header = new byte[12];
                    if (stream.Read(header, 0, header.Length) != header.Length)
                        return false;

                    return header[4] == (byte)'f' &&
                        header[5] == (byte)'t' &&
                        header[6] == (byte)'y' &&
                        header[7] == (byte)'p';
                }

                if (type == "audio")
                {
                    using var stream = File.OpenRead(path);
                    if (stream.Length < 12)
                        return false;

                    byte[] header = new byte[12];
                    if (stream.Read(header, 0, header.Length) != header.Length)
                        return false;

                    string extension = Path.GetExtension(path).ToLowerInvariant();
                    if (extension == ".mp3")
                    {
                        bool hasId3Tag = header[0] == (byte)'I' &&
                            header[1] == (byte)'D' &&
                            header[2] == (byte)'3';

                        bool hasMpegFrameSync = header[0] == 0xFF &&
                            (header[1] & 0xE0) == 0xE0;

                        return hasId3Tag || hasMpegFrameSync;
                    }

                    if (extension == ".wav")
                    {
                        return header[0] == (byte)'R' &&
                            header[1] == (byte)'I' &&
                            header[2] == (byte)'F' &&
                            header[3] == (byte)'F' &&
                            header[8] == (byte)'W' &&
                            header[9] == (byte)'A' &&
                            header[10] == (byte)'V' &&
                            header[11] == (byte)'E';
                    }

                    if (extension == ".ogg")
                        return header[0] == (byte)'O' &&
                            header[1] == (byte)'g' &&
                            header[2] == (byte)'g' &&
                            header[3] == (byte)'S';

                    if (extension == ".flac")
                        return header[0] == (byte)'f' &&
                            header[1] == (byte)'L' &&
                            header[2] == (byte)'a' &&
                            header[3] == (byte)'C';

                    return false;
                }

                if (type == "installer")
                {
                    using var stream = File.OpenRead(path);
                    string extension = Path.GetExtension(path).ToLowerInvariant();

                    if (extension == ".msi")
                    {
                        byte[] compoundFileHeader = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };
                        byte[] header = new byte[compoundFileHeader.Length];
                        if (stream.Read(header, 0, header.Length) != header.Length)
                            return false;

                        return header.SequenceEqual(compoundFileHeader);
                    }

                    if (extension == ".exe")
                    {
                        if (stream.Length < 64)
                            return false;

                        byte[] dosHeader = new byte[64];
                        if (stream.Read(dosHeader, 0, dosHeader.Length) != dosHeader.Length ||
                            dosHeader[0] != (byte)'M' ||
                            dosHeader[1] != (byte)'Z')
                            return false;

                        int peOffset = BitConverter.ToInt32(dosHeader, 0x3C);
                        if (peOffset < 64 || peOffset > stream.Length - 4)
                            return false;

                        stream.Position = peOffset;
                        byte[] peSignature = new byte[4];
                        if (stream.Read(peSignature, 0, peSignature.Length) != peSignature.Length)
                            return false;

                        return peSignature[0] == (byte)'P' &&
                            peSignature[1] == (byte)'E' &&
                            peSignature[2] == 0 &&
                            peSignature[3] == 0;
                    }

                    return false;
                }

                if (type == "text")
                {
                    byte[] bytes = File.ReadAllBytes(path);
                    if (bytes.Any(value => value == 0))
                        return false;

                    try
                    {
                        _ = new UTF8Encoding(false, true).GetString(bytes);
                        return true;
                    }
                    catch (DecoderFallbackException)
                    {
                        return false;
                    }
                }

                return false;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
            catch (NotSupportedException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private sealed class AssetCatalog
        {
            public System.Collections.Generic.List<AssetDefinition> Assets { get; set; } = new();
        }

        private sealed class AssetDefinition
        {
            public string Id { get; set; } = String.Empty;
            public string Type { get; set; } = String.Empty;
            public string FileName { get; set; } = String.Empty;
            public string Url { get; set; } = String.Empty;
            public string Sha256 { get; set; } = String.Empty;
            public bool Enabled { get; set; }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfo(uint action, uint param, string value, uint winIniFlags);
    }
}
