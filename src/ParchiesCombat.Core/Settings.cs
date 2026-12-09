using System.Text.Json;
using System.Text.Json.Serialization;

namespace ParchiesCombat;

/// <summary>
/// Your upload key and the site's address, kept in settings.json in your own profile
/// (%APPDATA%\ParchiesCombat on Windows), with the folder you chose and which old logs have been sent. Nothing
/// else is stored.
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
