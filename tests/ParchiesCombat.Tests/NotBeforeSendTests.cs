using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ParchiesCombat;

namespace ParchiesCombat.Tests;

/// <summary>
/// Proof, end to end, that nothing from before the "don't send before" date leaves the PC: a real backfill sends
/// to a little local server that records every upload, from a live log and a rotated-out zip that both run from
/// 2025 into 2026.
/// </summary>
public sealed class NotBeforeSendTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("parchies-notbefore-").FullName;

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PARCHIES_COMBAT_HOME", TestHome.Default);
        Directory.Delete(_folder, recursive: true);
    }

    static string Line(DateTime local, string text) =>
        $"[{local.ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture)}] {text}";

    static long Unix(DateTime local) => new DateTimeOffset(local).ToUnixTimeSeconds();

    /// <summary>A raid every evening from 20 Dec 2025 to 10 Jan 2026, a hit a minute for two hours.</summary>
    static List<string> Raids()
    {
        var lines = new List<string>();
        for (var day = new DateTime(2025, 12, 20); day <= new DateTime(2026, 1, 10); day = day.AddDays(1))
        {
            for (var m = 0; m < 120; m++)
            {
                lines.Add(Line(day.AddHours(19).AddMinutes(m), $"Bob slashes a gnoll for {10 + m} points of damage."));
            }
        }
        return lines;
    }

    static List<RaidNight> Nights()
    {
        var nights = new List<RaidNight>();
        for (var day = new DateTime(2025, 12, 20, 0, 0, 0, DateTimeKind.Local); day <= new DateTime(2026, 1, 10); day = day.AddDays(1))
        {
            nights.Add(new RaidNight(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "Raid", Unix(day.AddHours(18)), Unix(day.AddHours(23))));
        }
        return nights;
    }

    [Fact]
    public async Task A_backfill_with_a_2026_cutoff_never_sends_a_2025_line()
    {
        var lines = Raids();
        File.WriteAllLines(Path.Combine(_folder, "eqlog_Bob_pq.proj.txt"), lines);
        using (var zip = ZipFile.Open(Path.Combine(_folder, "eqlog_Bob_pq.proj.2026-01-05.bak.zip"), ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("eqlog_Bob_pq.proj.txt").Open()))
        {
            lines.ForEach(writer.WriteLine);
        }

        // A local server that accepts every upload and keeps its body.
        var port = FreePort();
        using var server = new HttpListener();
        server.Prefixes.Add($"http://localhost:{port}/");
        server.Start();
        var bodies = new List<JsonDocument>();
        var serving = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await server.GetContextAsync();
                }
                catch (HttpListenerException)
                {
                    return;
                }
                using (var gz = new GZipStream(context.Request.InputStream, CompressionMode.Decompress))
                {
                    lock (bodies)
                    {
                        bodies.Add(JsonDocument.Parse(gz));
                    }
                }
                context.Response.ContentType = "application/json";
                var answer = """{"id":"00000000-0000-0000-0000-000000000000","accepted":1,"message":"ok"}"""u8.ToArray();
                await context.Response.OutputStream.WriteAsync(answer);
                context.Response.Close();
            }
        });

        Environment.SetEnvironmentVariable("PARCHIES_COMBAT_HOME", Path.Combine(_folder, "home"));
        var settings = new Settings { Server = $"http://localhost:{port}", Key = "pc_test", NotBefore = "2026-01-01" };
        using var uploader = new Uploader(settings);
        var result = await Backfill.RunAsync(LogFile.ForBackfill(_folder), Nights(), uploader, settings, again: false, _ => { });
        server.Stop();
        await serving;

        var cutoff = Unix(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Local));
        Assert.Equal(2, result.Logs);
        Assert.NotEmpty(bodies);
        foreach (var body in bodies)
        {
            Assert.True(body.RootElement.GetProperty("from").GetInt64() >= cutoff, "an upload's span starts before 2026");
            foreach (var e in body.RootElement.GetProperty("events").EnumerateArray())
            {
                Assert.True(e.GetProperty("t").GetInt64() >= cutoff, "an event from before 2026 was sent");
            }
        }
        // Ten 2026 nights, from each of the two files, a hit a minute for two hours.
        Assert.Equal(2 * 10 * 120, bodies.Sum(b => b.RootElement.GetProperty("events").GetArrayLength()));
        Assert.True(result.Earliest >= cutoff);
    }

    /// <summary>A port nothing is listening on.</summary>
    static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try
        {
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        finally
        {
            probe.Stop();
        }
    }
}
