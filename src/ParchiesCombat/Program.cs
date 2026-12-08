using System.Globalization;
using System.Text;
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
    switch (args[0].ToLowerInvariant())
    {
        case "setup":
            return Setup(options);
        case "preview":
            return Preview(options);
        case "upload":
            return await Upload(options);
        case "watch":
            return await Watch(options);
        case "version":
            Console.WriteLine(Uploader.ClientName);
            return 0;
        default:
            throw new UserError($"Unknown command '{args[0]}'. Run parchies-combat help.");
    }
}

static void Help()
{
    Console.WriteLine($"""
        {Uploader.ClientName}: share the combat lines of your EverQuest log with Parchies.

        Only combat is ever read or sent: hits, non-melee damage, your DoTs, deaths, your own spell casts,
        zone changes and pets naming their owner. Chat never is. Use preview to see exactly what would be sent.

          parchies-combat setup <key> [--server <address>]
              Saves your upload key (from the DPS page on Parchies) in {Settings.FilePath}.

          parchies-combat preview <log> [time span] [--out <file>]
              Reads the log and writes the exact upload to a file (preview.json unless --out), sending nothing.

          parchies-combat upload <log> [time span]
              Sends the combat in the time span. Sending the same span again replaces it; nothing counts twice.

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
    var key = options.Positional ?? throw new UserError("Give the key: parchies-combat setup <key>");
    var settings = Settings.Load();
    settings.Key = key.Trim();
    if (options.Get("server") is { } server)
    {
        if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Host != "localhost"))
        {
            throw new UserError("The server must be an https:// address.");
        }
        settings.Server = server.TrimEnd('/');
    }
    settings.Save();
    Console.WriteLine($"Saved. Uploads go to {settings.Server}.");
    return 0;
}

static int Preview(Options options)
{
    var log = options.Log();
    var (from, to) = options.Span();
    var read = log.Read(from, to);
    var bodies = Uploader.Split(log, from, to, read.Events);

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

static async Task<int> Watch(Options options)
{
    var log = options.Log();
    var every = TimeSpan.FromSeconds(Math.Clamp(options.Int("every") ?? 30, 10, 600));
    using var uploader = new Uploader(Settings.Load());
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        stop.Cancel();
    };

    var parser = new LogParser(log.Character);
    var pending = new List<CombatEvent>();
    long? spanFrom = null;
    long lastLineTime = 0;
    var position = new FileInfo(log.Path).Length; // only what is written from now on
    var partial = "";

    Console.WriteLine($"Watching {log.Path} as {log.Character}. Sending every {every.TotalSeconds:0} seconds; Ctrl+C to stop.");
    var nextSend = DateTime.UtcNow + every;
    while (true)
    {
        var stopping = stop.IsCancellationRequested;

        // Read whatever EverQuest has added.
        var length = new FileInfo(log.Path).Length;
        if (length < position)
        {
            position = 0; // the log was cleared or replaced
        }
        if (length > position)
        {
            using var stream = log.OpenShared();
            stream.Seek(position, SeekOrigin.Begin);
            var bytes = new byte[length - position];
            stream.ReadExactly(bytes);
            position = length;

            var lines = (partial + Encoding.Latin1.GetString(bytes)).Split('\n');
            partial = lines[^1]; // a line EQ hasn't finished writing yet
            foreach (var raw in lines[..^1])
            {
                var line = raw.TrimEnd('\r');
                if (parser.TimeOf(line) is { } t)
                {
                    lastLineTime = Math.Max(lastLineTime, t);
                    spanFrom ??= t;
                }
                if (parser.Parse(line) is { } e)
                {
                    pending.Add(e);
                }
            }
        }

        if (spanFrom != null && (DateTime.UtcNow >= nextSend || stopping))
        {
            // A second is complete once a later one has started; when stopping, everything is.
            var cutoff = stopping ? lastLineTime + 1 : lastLineTime;
            var ready = pending.Where(e => e.Time < cutoff).ToList();
            if (cutoff > spanFrom && ready.Count > 0)
            {
                try
                {
                    foreach (var body in Uploader.Split(log, spanFrom.Value, cutoff, ready))
                    {
                        var answer = await uploader.SendAsync(body, CancellationToken.None);
                        Console.WriteLine($"{DateTime.Now:HH:mm:ss} sent {body.Events.Count:N0} events. {answer.Message}".TrimEnd());
                    }
                    pending.RemoveAll(e => e.Time < cutoff);
                    spanFrom = cutoff;
                }
                catch (UserError ex)
                {
                    // Kept, and tried again next time.
                    Console.WriteLine($"{DateTime.Now:HH:mm:ss} not sent ({ex.Message}); will try again.");
                    if (stopping)
                    {
                        Console.WriteLine("Stopped with some combat unsent: run upload with --since to send it.");
                    }
                }
            }
            nextSend = DateTime.UtcNow + every;
        }

        if (stopping)
        {
            Console.WriteLine("Stopped.");
            return 0;
        }
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), stop.Token);
        }
        catch (TaskCanceledException)
        {
            // Ctrl+C: one more pass to send what's left.
        }
    }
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
                if (i + 1 >= args.Length)
                {
                    throw new UserError($"{args[i]} needs a value.");
                }
                options._named[args[i][2..]] = args[++i];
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
