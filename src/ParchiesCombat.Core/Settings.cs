using System.Text.Json;
using System.Text.Json.Serialization;

namespace ParchiesCombat;

/// <summary>
/// Your upload key and the site's address, kept in settings.json in your own profile
/// (%APPDATA%\ParchiesCombat on Windows), with the folder you chose, your choices about what is sent, and which old
/// logs have been sent. Nothing else is stored.
/// </summary>
public sealed class Settings
{
    public const string DefaultServer = "https://parchies.dungey.com.au";

    [JsonPropertyName("server")]
    public string Server { get; set; } = DefaultServer;

    /// <summary>Your upload key from the site's DPS page. Treat it like a password.</summary>
    [JsonPropertyName("key")]
    public string? Key { get; set; }

    /// <summary>Your EverQuest folder, as last chosen in the window app.</summary>
    [JsonPropertyName("everQuestFolder")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EverQuestFolder { get; set; }

    /// <summary>
    /// Nothing from before this date (yyyy-MM-dd, your PC's own midnight) is ever sent: for logs that go back to
    /// before you raided with this guild. Live sending, uploads and backfills all keep to it.
    /// </summary>
    [JsonPropertyName("notBefore")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NotBefore { get; set; }

    /// <summary>The start of <see cref="NotBefore"/>'s day, in Unix seconds UTC; null if there's no date.</summary>
    [JsonIgnore]
    public long? NotBeforeUnix =>
        DateOnly.TryParseExact(NotBefore, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day)
            ? new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)).ToUnixTimeSeconds()
            : null;

    /// <summary>
    /// Share which zone you're in with the guild (on unless you turn it off). While sending live, the zone you're
    /// in is sent as you enter it, and again every minute or so while you're playing, so the guild's raid tools
    /// can follow you. Turned off, no zone is ever sent: not live, and not in uploads either.
    /// </summary>
    [JsonPropertyName("shareZone")]
    public bool ShareZone { get; set; } = true;

    /// <summary>
    /// The rotated-out logs a backfill has already sent in full ("file name|size"), so the next backfill skips them.
    /// They never change, so once is enough.
    /// </summary>
    [JsonPropertyName("sentArchives")]
    public List<string> SentArchives { get; set; } = [];

    /// <summary>Where settings.json is kept: PARCHIES_COMBAT_HOME if set (for testing), otherwise your profile.</summary>
    public static string Folder =>
        Environment.GetEnvironmentVariable("PARCHIES_COMBAT_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ParchiesCombat");

    public static string FilePath => Path.Combine(Folder, "settings.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        if (!File.Exists(FilePath))
        {
            return new Settings();
        }
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (JsonException)
        {
            throw new UserError($"{FilePath} can't be read. Delete it and run setup again.");
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }
}
