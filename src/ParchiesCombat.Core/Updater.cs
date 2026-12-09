using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ParchiesCombat;

/// <summary>A download of one of the release's exes, and the SHA-256 it must have.</summary>
public sealed record ReleaseDownload(
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("sha256")] string Sha256);

/// <summary>The release Parchies says the apps should be on (GET api/combat/client-release).</summary>
public sealed record ClientRelease(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("notes")] string? Notes,
    [property: JsonPropertyName("gui")] ReleaseDownload? Gui,
    [property: JsonPropertyName("cli")] ReleaseDownload? Cli,
    [property: JsonPropertyName("rollback")] bool Rollback);

/// <summary>
/// Keeps the app up to date. It asks Parchies which release to be on, downloads that exe from the project's GitHub
/// releases (and nowhere else), checks the download's SHA-256 against the one Parchies gave, then puts it in place
/// of the running exe, keeping the old one beside it as *.previous.exe. Parchies supplies the fingerprint and
/// GitHub the file, so a bad exe would need both broken into. Nothing is ever updated without being asked.
/// </summary>
public static class Updater
{
    /// <summary>The only place an update is ever downloaded from.</summary>
    public const string DownloadsFrom = "https://github.com/Empirisoft/parchies-combat/releases/download/";

    public static Version Current => typeof(Updater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, v.Build) : new Version(0, 0, 0);

    /// <summary>Asks Parchies for the release to be on. Null if it can't be reached or has none set.</summary>
    public static async Task<ClientRelease?> CheckAsync(string server, CancellationToken cancel = default)
    {
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(server.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(Uploader.ClientName);
            using var response = await http.GetAsync("api/combat/client-release", cancel);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<ClientRelease>(cancel) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether to move to this release: it's newer, or Parchies is rolling a bad release back to it.
    /// </summary>
    public static bool ShouldMoveTo(ClientRelease release, Version current) =>
        Version.TryParse(release.Version, out var v) && (v > current || (release.Rollback && v != current));

    /// <summary>
    /// The exe this app runs as, if it can update itself: a published single-file exe, not one run with
    /// "dotnet" from the source. Null otherwise.
    /// </summary>
    public static string? ExePath =>
        Environment.ProcessPath is { } path && !Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? path
            : null;

    /// <summary>Where the exe it replaces is kept.</summary>
    public static string PreviousPath(string exePath) =>
        Path.Combine(Path.GetDirectoryName(exePath)!, Path.GetFileNameWithoutExtension(exePath) + ".previous.exe");

    /// <summary>
    /// Downloads the release's exe, checks it, and puts it in place of <paramref name="exePath"/>, the old one kept
    /// as *.previous.exe. The running app carries on as it was until it's restarted. Throws a UserError, having
    /// changed nothing, if the download is from anywhere else, doesn't match its SHA-256, or the folder can't be
    /// written to.
    /// </summary>
    /// <param name="downloadsFrom">For tests only: where downloads may come from instead of GitHub.</param>
    public static async Task InstallAsync(ReleaseDownload download, string exePath, Action<string> report, CancellationToken cancel = default,
        string downloadsFrom = DownloadsFrom)
    {
        if (!download.Url.StartsWith(downloadsFrom, StringComparison.Ordinal))
        {
            throw new UserError($"Not updating: the download isn't from {downloadsFrom}.");
        }

        var folder = Path.GetDirectoryName(exePath)!;
        var incoming = exePath + ".download";
        try
        {
            report("Downloading the update…");
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd(Uploader.ClientName);
                using var response = await http.GetAsync(download.Url, HttpCompletionOption.ResponseHeadersRead, cancel);
                response.EnsureSuccessStatusCode();
                await using var file = File.Create(incoming);
                await response.Content.CopyToAsync(file, cancel);
            }

            string hash;
            await using (var file = File.OpenRead(incoming))
            {
                hash = Convert.ToHexString(await SHA256.HashDataAsync(file, cancel));
            }
            if (!hash.Equals(download.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new UserError("Not updating: the download doesn't match the fingerprint Parchies gave for it. Nothing was changed.");
            }

            // A single-file app loads parts of itself from its exe as it goes, by the exe's name. Once the new exe
            // has that name, the old app can't load anything more, so what the restart needs is loaded first.
            Preload();

            // Windows lets a running exe be renamed, though not overwritten: the old one steps aside, the new one
            // takes its name.
            var previous = PreviousPath(exePath);
            File.Delete(previous);
            File.Move(exePath, previous);
            try
            {
                File.Move(incoming, exePath);
            }
            catch
            {
                File.Move(previous, exePath);
                throw;
            }
            report("Update in place.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or HttpRequestException)
        {
            throw new UserError($"Couldn't update in {folder} ({ex.Message}). Download it from the releases page instead.");
        }
        finally
        {
            if (File.Exists(incoming))
            {
                File.Delete(incoming);
            }
        }
    }

    /// <summary>Loads what <see cref="Restart"/> needs, while the running exe is still the one it was started from.</summary>
    static void Preload()
    {
        RuntimeHelpers.RunClassConstructor(typeof(Process).TypeHandle);
        RuntimeHelpers.RunClassConstructor(typeof(ProcessStartInfo).TypeHandle);
        RuntimeHelpers.PrepareMethod(typeof(Updater).GetMethod(nameof(Restart))!.MethodHandle);
    }

    /// <summary>
    /// Starts the (new) exe, telling it it has just been updated, and ends this one at once: after the swap this
    /// process can't safely load anything more from its exe, so it mustn't run on (closing a window, say).
    /// </summary>
    public static void Restart(string exePath)
    {
        Process.Start(new ProcessStartInfo(exePath, "--updated") { UseShellExecute = false });
        Environment.Exit(0);
    }
}
