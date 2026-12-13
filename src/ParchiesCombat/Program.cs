using System.Globalization;
using ParchiesCombat;

// parchies-combat: sends the combat lines of your EverQuest log to Parchies, which puts every raider's view of a
// fight together into one agreed set of damage totals. Run with no arguments for help.

try
{
    return await Run(args);
}
catch (UserError ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static async Task<int> Run(string[] args)
{
    if (args.Length == 0 || args[0] is "help" or "-h" or "--help" or "/?")
    {
        Help();
        return 0;
    }

    var options = Options.Parse(args.Skip(1).ToArray());
    var command = args[0].ToLowerInvariant();
    if (command is "upload" or "backfill" or "watch")
    {
        await MentionUpdate();
    }
    switch (command)
    {
        case "setup":
            return Setup(options);
        case "preview":
            return Preview(options);
        case "upload":
            return await Upload(options);
        case "backfill":
            return await BackfillNights(options);
        case "watch":
            return await Watch(options);
        case "version":
            Console.WriteLine(Uploader.ClientName);
            return 0;
        case "update":
            return await Update();
        default:
            throw new UserError($"Unknown command '{args[0]}'. Run parchies-combat help.");
    }
}

// Says, in one line, when Parchies has a newer version out. Never updates by itself.
static async Task MentionUpdate()
{
    using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    if (await Updater.CheckAsync(Settings.Load().Server, quick.Token) is { } release && Updater.ShouldMoveTo(release, Updater.Current))
    {
        Console.WriteLine($"Version {release.Version} is out: parchies-combat update gets it.");
    }
}

// Moves to the release Parchies says to be on: downloads it from GitHub, checks its SHA-256 against the one
// Parchies gave, and puts it in place of this exe, the old one kept as parchies-combat.previous.exe.
static async Task<int> Update()
{
    var release = await Updater.CheckAsync(Settings.Load().Server)
                  ?? throw new UserError("Couldn't ask Parchies which version is current. Try again later.");
    if (!Updater.ShouldMoveTo(release, Updater.Current))
    {
        Console.WriteLine($"Up to date: {Updater.Current}.");
        return 0;
    }
    if (Updater.ExePath is not { } exe || release.Cli is not { } download)
    {
        throw new UserError($"Version {release.Version} is out: download it from https://github.com/Empirisoft/parchies-combat/releases/latest");
    }
    Console.WriteLine(release.Rollback
        ? $"Parchies is moving everyone back to {release.Version} (from {Updater.Current})."
        : $"Updating from {Updater.Current} to {release.Version}.");
    if (release.Notes is { Length: > 0 } notes)
    {
        Console.WriteLine(notes);
    }
    await Updater.InstallAsync(download, exe, Console.WriteLine);
    Console.WriteLine($"Done. The version before is kept as {Path.GetFileName(Updater.PreviousPath(exe))}.");
    return 0;
}

static void Help()
{
    Console.WriteLine($"""
        {Uploader.ClientName}: share the combat lines of your EverQuest log with Parchies.

        Only combat is ever read or sent: hits, non-melee damage, your DoTs, deaths, your own spell casts,
        zone changes and pets naming their owner; and, from Zeal while watching, who is in your raid (names,
        levels, classes). Chat never is. Use preview to see exactly what would be sent.

          parchies-combat setup <key> [--server <address>] [--not-before <yyyy-MM-dd>] [--share-zone on|off]
              Saves your upload key (from the DPS page on Parchies) in {Settings.FilePath}.
              --not-before 2026-01-01 means nothing from before that date is ever sent (for logs that go back
              to before you raided with this guild); setup --not-before none clears it.
              --share-zone off: your zone is never sent (watch shares it as you play, and uploads carry zone
              changes, unless it's off). No key needed to change either.

          parchies-combat preview <log> [time span] [--out <file>]
              Reads the log and writes the exact upload to a file (preview.json unless --out), sending nothing.

          parchies-combat upload <log> [time span]
              Sends the combat in the time span. Sending the same span again replaces it; nothing counts twice.

          parchies-combat backfill <log> [--preview] [--again]
              Sends your past raids: only the combat inside the raid nights Parchies knows of (OpenDKP and
              Parchies raids), one upload per night, for every character's log in the folder, including old
              logs a log tool rotated out (eqlog_Name_pq.proj.2026-11-29.bak.zip). With --preview, lists the
              nights it found and sends nothing. Sending a night again replaces it. Rotated-out logs are
              remembered once sent and skipped next time, unless --again.

          parchies-combat update
              Gets the newest version, if there is one: downloaded from the project's GitHub releases, checked
              against the fingerprint Parchies gives for it, and put in place of this exe. The version before is
              kept beside it as parchies-combat.previous.exe. upload, backfill and watch mention a new version;
              nothing updates by itself.

          parchies-combat watch <log> [--every <seconds>]
              Sends new combat as you play (every 30 seconds unless --every). Start it before the raid;
              Ctrl+C to stop.

        <log> is your log file (eqlog_Name_server.txt) or your EverQuest folder; with a folder, the log written
        to most recently is used, or --character <name>'s.

        [time span] is --since <hours>h (or <minutes>m; 8h unless given), or --from "2026-12-08 19:00" with
        an optional --to "2026-12-08 23:00", in your PC's own time.
        """);
}

static int Setup(Options options)
{
    var settings = Settings.Load();
    var notBefore = options.Get("not-before");
    var shareZone = options.Get("share-zone");
    if (options.Positional is { } key)
    {
        settings.Key = key.Trim();
    }
    else if (notBefore == null && shareZone == null)
    {
        throw new UserError("Give the key: parchies-combat setup <key>");
    }
    if (shareZone != null)
    {
        settings.ShareZone = shareZone switch
        {
            "on" or "yes" => true,
            "off" or "no" => false,
            _ => throw new UserError("--share-zone takes on or off.")
        };
    }
    if (notBefore != null)
    {
        if (notBefore is "none" or "off")
        {
            settings.NotBefore = null;
        }
        else if (DateOnly.TryParseExact(notBefore, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
        {
            settings.NotBefore = notBefore;
        }
        else
        {
            throw new UserError("--not-before takes a date like 2026-01-01 (or none).");
        }
    }
    if (options.Get("server") is { } server)
    {
        if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Host != "localhost"))
        {
            throw new UserError("The server must be an https:// address.");
        }
        settings.Server = server.TrimEnd('/');
    }
    settings.Save();
    Console.WriteLine($"Saved. Uploads go to {settings.Server}." + (settings.NotBefore is { } d ? $" Nothing from before {d} is sent." : "")
                      + (settings.ShareZone ? " Your zone is shared while sending live." : " Your zone is never sent."));
    return 0;
}

static int Preview(Options options)
{
    var log = options.Log();
    var (from, to) = options.Span();
    var read = log.Read(from, to);
    var settings = Settings.Load();
    var bodies = Uploader.Split(log, from, to, read.Events)
        .Select(b => Uploader.Cut(b, settings.NotBeforeUnix)).OfType<UploadBody>()
        .Select(b => Uploader.WithoutZonesUnless(settings.ShareZone, b)).ToList();

    var outPath = Path.GetFullPath(options.Get("out") ?? "preview.json");
    using (var file = File.Create(outPath))
    {
        // The uploads exactly as they would be sent, one per line.
        foreach (var body in bodies)
        {
            file.Write(Uploader.Serialise(body));
            file.WriteByte((byte)'\n');
        }
    }

    Summarise(log, from, to, read);
    Console.WriteLine($"Nothing was sent. The exact upload is in {outPath}");
    return 0;
}

static async Task<int> Upload(Options options)
{
    var log = options.Log();
    var (from, to) = options.Span();
    var read = log.Read(from, to);
    Summarise(log, from, to, read);
    if (read.Events.Count == 0)
    {
        Console.WriteLine("No combat in that span: nothing sent.");
        return 0;
    }

    using var uploader = new Uploader(Settings.Load());
    foreach (var body in Uploader.Split(log, from, to, read.Events))
    {
        var answer = await uploader.SendAsync(body);
        Console.WriteLine($"Sent {body.Events.Count:N0} events. {answer.Message}".TrimEnd());
    }
    return 0;
}

static async Task<int> BackfillNights(Options options)
{
    var path = options.Positional ?? throw new UserError("Give your EverQuest folder (or one log file).");
    var logs = LogFile.ForBackfill(path);
    if (logs.Count == 0)
    {
        throw new UserError($"There are no EverQuest logs in {path}.");
    }

    var settings = Settings.Load();
    using var uploader = new Uploader(settings);
    var nights = await uploader.RaidNightsAsync();
    var archives = logs.Count(l => l.IsArchive);
    Console.WriteLine($"Parchies knows {nights.Count:N0} raid nights. {logs.Count - archives} live log(s), {archives} rotated-out log(s).");

    var preview = options.Get("preview") != null;
    var result = await Backfill.RunAsync(logs, nights, preview ? null : uploader, settings, again: options.Get("again") != null, Console.WriteLine);
    if (result.Skipped > 0)
    {
        Console.WriteLine($"{result.Skipped} rotated-out log(s) were sent before and left alone (--again sends them again).");
    }
    if (settings.NotBefore is { } cutoff)
    {
        Console.WriteLine($"Keeping to your \"don't send before\" date: nothing from before {cutoff}.");
    }
    var earliest = result.Earliest is { } t ? DateTimeOffset.FromUnixTimeSeconds(t).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) : "none";
    Console.WriteLine(preview
        ? $"Nothing was sent: {result.Nights} raid nights, {result.Events:N0} events would go. The earliest would be from {earliest}."
        : $"Done: {result.Nights} raid nights, {result.Events:N0} events sent. The earliest was from {earliest}.");
    return 0;
}

static async Task<int> Watch(Options options)
{
    var path = options.Positional ?? throw new UserError("Give your EverQuest folder (or one log file).");
    if (!Directory.Exists(path) && !File.Exists(path))
    {
        throw new UserError($"Can't find {path}.");
    }
    var every = TimeSpan.FromSeconds(Math.Clamp(options.Int("every") ?? 30, 10, 600));
    using var uploader = new Uploader(Settings.Load());
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        stop.Cancel();
    };

    Console.WriteLine($"Watching {Path.GetFullPath(path)}. Sending every {every.TotalSeconds:0} seconds; Ctrl+C to stop.");
    Console.WriteLine(uploader.ShareZone
        ? "Your zone is shared with the guild as you play (turn it off: parchies-combat setup --share-zone off)."
        : "Your zone isn't sent (share-zone is off).");
    var watcher = new LogWatcher(path, uploader, every, message => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {message}"));
    await watcher.RunAsync(stop.Token);
    Console.WriteLine($"Stopped. {watcher.EventsSent:N0} events sent.");
    return 0;
}

static void Summarise(LogFile log, long from, long to, ReadResult read)
{
    static string Local(long t) => DateTimeOffset.FromUnixTimeSeconds(t).ToLocalTime().ToString("ddd d MMM yyyy HH:mm", CultureInfo.InvariantCulture);
    Console.WriteLine($"Log: {log.Path} ({log.Character})");
    Console.WriteLine($"Span: {Local(from)} to {Local(to)}");
    Console.WriteLine($"Lines in span: {read.LinesInSpan:N0}; combat events kept: {read.Events.Count:N0}; everything else left out.");
    foreach (var group in read.Events.GroupBy(e => e.Kind).OrderByDescending(g => g.Count()))
    {
        Console.WriteLine($"  {group.Key,-12} {group.Count(),9:N0}");
    }
}

/// <summary>The command line after the command: one positional value and --name value pairs.</summary>
sealed class Options
{
    readonly Dictionary<string, string> _named = new(StringComparer.OrdinalIgnoreCase);

    public string? Positional { get; private set; }

    public static Options Parse(string[] args)
    {
        var options = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                // A flag on its own (--preview) is "true"; otherwise the next word is its value.
                var hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
                options._named[args[i][2..]] = hasValue ? args[++i] : "true";
            }
            else if (options.Positional == null)
            {
                options.Positional = args[i];
            }
            else
            {
                throw new UserError($"Didn't expect '{args[i]}'. Put quotes around a path with spaces.");
            }
        }
        return options;
    }

    public string? Get(string name) => _named.TryGetValue(name, out var value) ? value : null;

    public int? Int(string name) => Get(name) is { } v
        ? int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new UserError($"--{name} must be a whole number.")
        : null;

    public LogFile Log() => LogFile.Find(Positional ?? throw new UserError("Give your log file or EverQuest folder."), Get("character"));

    /// <summary>The time span asked for, as Unix seconds UTC: from included, to not.</summary>
    public (long From, long To) Span()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 1;
        if (Get("from") is { } fromText)
        {
            var from = LocalTime(fromText, "--from");
            var to = Get("to") is { } toText ? LocalTime(toText, "--to") : now;
            if (to <= from)
            {
                throw new UserError("--to must be after --from.");
            }
            return (from, to);
        }

        var since = Get("since") ?? "8h";
        var unit = since[^1];
        if (!int.TryParse(since[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || amount <= 0 || (unit != 'h' && unit != 'm'))
        {
            throw new UserError("--since is hours or minutes: 4h, 90m.");
        }
        return (now - (unit == 'h' ? amount * 3600L : amount * 60L), now);
    }

    static long LocalTime(string text, string option)
    {
        if (!DateTime.TryParseExact(text, ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var local))
        {
            throw new UserError($"{option} must look like \"2026-12-08 19:00\".");
        }
        return new DateTimeOffset(local).ToUnixTimeSeconds();
    }
}
