using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace ParchiesCombat;

/// <summary>Sends uploads to Parchies: HTTPS, gzip, your key in the Authorization header.</summary>
public sealed class Uploader : IDisposable
{
    /// <summary>An upload over this many events is split into several, each covering its own span of time.</summary>
    public const int MaxEventsPerUpload = 40_000;

    public static string ClientName => "parchies-combat/" + (typeof(Uploader).Assembly.GetName().Version?.ToString(3) ?? "0");

    readonly HttpClient _http;
    readonly string _key;

    /// <summary>Nothing before this (Unix seconds UTC) is sent: the settings' "don't send before" date.</summary>
    public long? NotBefore { get; }

    /// <summary>The settings' "share my zone": off, no zone is sent, in uploads or live.</summary>
    public bool ShareZone { get; }

    public Uploader(Settings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Key))
        {
            throw new UserError("No upload key yet. Get one from the DPS page on Parchies, then run:  parchies-combat setup <key>");
        }
        _key = settings.Key.Trim();
        NotBefore = settings.NotBeforeUnix;
        ShareZone = settings.ShareZone;
        _http = new HttpClient { BaseAddress = new Uri(settings.Server.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(100) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(ClientName);
    }

    /// <summary>
    /// The upload without anything before <paramref name="notBefore"/>: its span starts there at the earliest, and
    /// earlier events are dropped. Null when the whole span is before it.
    /// </summary>
    public static UploadBody? Cut(UploadBody body, long? notBefore)
    {
        if (notBefore is not { } cutoff || body.From >= cutoff)
        {
            return body;
        }
        if (body.To <= cutoff)
        {
            return null;
        }
        return body with { From = cutoff, Events = body.Events.Where(e => e.Time >= cutoff).ToList() };
    }

    /// <summary>With "share my zone" off, the upload without its zone events: no zone is ever sent.</summary>
    public static UploadBody WithoutZonesUnless(bool shareZone, UploadBody body) =>
        shareZone || !body.Events.Any(e => e.Kind == EventKind.Zone)
            ? body
            : body with { Events = body.Events.Where(e => e.Kind != EventKind.Zone).ToList() };

    /// <summary>The JSON exactly as it is sent (before gzip): what preview writes out.</summary>
    public static byte[] Serialise(UploadBody body) => JsonSerializer.SerializeToUtf8Bytes(body);

    public sealed record Answer(string? Id, int Accepted, string? Message);

    public async Task<Answer> SendAsync(UploadBody body, CancellationToken cancel = default)
    {
        // Every way of sending comes through here, so this is where the "don't send before" date is kept to.
        if (Cut(body, NotBefore) is not { } kept)
        {
            return new Answer(null, 0, "All of it is before your \"don't send before\" date: not sent.");
        }
        body = kept;
        body = WithoutZonesUnless(ShareZone, body);
        var json = Serialise(body);
        using var gz = new MemoryStream();
        using (var zip = new GZipStream(gz, CompressionLevel.Optimal, leaveOpen: true))
        {
            zip.Write(json);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/combat/uploads");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        request.Headers.Add("X-Parchies-Client", ClientName);
        request.Content = new ByteArrayContent(gz.ToArray());
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Content.Headers.ContentEncoding.Add("gzip");

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancel);
        }
        catch (HttpRequestException ex)
        {
            throw new UserError($"Couldn't reach {_http.BaseAddress}: {ex.Message}");
        }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new UserError($"{_http.BaseAddress} took too long to answer.");
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancel);
            Answer? answer = null;
            try
            {
                answer = JsonSerializer.Deserialize<Answer>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }
            catch (JsonException)
            {
                // Not JSON (a proxy's error page): fall through to the status code.
            }

            if (response.IsSuccessStatusCode)
            {
                return answer ?? new Answer(null, body.Events.Count, null);
            }
            var message = answer?.Message ?? $"The site answered {(int)response.StatusCode} {response.ReasonPhrase}.";
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                message += " Check your key on the DPS page and run setup again.";
            }
            throw new UserError(message, (int)response.StatusCode);
        }
    }

    /// <summary>
    /// Where a character is: the zone they entered (and when), and when their log last had a line, all in Unix
    /// seconds UTC. Sent while sending live, unless "share my zone" is off (then this refuses).
    /// </summary>
    public sealed record Location(string Client, string Logger, string Zone, long Entered, long Seen);

    public async Task SendLocationAsync(string logger, string zone, long entered, long seen, CancellationToken cancel = default)
    {
        if (!ShareZone)
        {
            throw new InvalidOperationException("Share my zone is off: no zone is sent.");
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/combat/location");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        request.Headers.Add("X-Parchies-Client", ClientName);
        request.Content = JsonContent.Create(new Location(ClientName, logger, zone, entered, seen), options: new JsonSerializerOptions(JsonSerializerDefaults.Web));

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancel);
        }
        catch (HttpRequestException ex)
        {
            throw new UserError($"Couldn't reach {_http.BaseAddress}: {ex.Message}");
        }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new UserError($"{_http.BaseAddress} took too long to answer.");
        }
        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                return;
            }
            string? message = null;
            try
            {
                message = JsonSerializer.Deserialize<Answer>(await response.Content.ReadAsStringAsync(cancel), new JsonSerializerOptions(JsonSerializerDefaults.Web))?.Message;
            }
            catch (JsonException)
            {
                // Not JSON: the status code says enough.
            }
            throw new UserError(message ?? $"The site answered {(int)response.StatusCode} {response.ReasonPhrase}.", (int)response.StatusCode);
        }
    }

    public sealed record HpSeen(string Name, int Hp);

    public sealed record HpReport(string Client, string Logger, List<HpSeen> Members);

    /// <summary>
    /// What this game sees of the raid's hit points, in thousandths, sent the moment it changes. The site agrees
    /// one value per raider between everyone sending, so many senders don't multiply a hit.
    /// </summary>
    public Task SendHpAsync(string logger, List<HpSeen> members, CancellationToken cancel = default) =>
        PostQuietlyAsync("api/combat/hp", new HpReport(ClientName, logger, members), cancel);

    public sealed record TargetReport(string Client, string Logger, string? Name, int Level, int Class, int Race, int Zone, int SpawnId);

    /// <summary>The NPC the character has targeted (null: none), for the card beside the raid on the site.</summary>
    public Task SendTargetAsync(string logger, PlayerTarget? target, CancellationToken cancel = default) =>
        PostQuietlyAsync("api/combat/target", new TargetReport(ClientName, logger, target?.Name, target?.Level ?? 0, target?.Class ?? 0,
            target?.Race ?? 0, target?.Zone ?? 0, target?.SpawnId ?? 0), cancel);

    /// <summary>A POST the site answers with nothing but a status: a failure becomes a UserError carrying its status code.</summary>
    async Task PostQuietlyAsync(string path, object body, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        request.Headers.Add("X-Parchies-Client", ClientName);
        request.Content = JsonContent.Create(body, body.GetType(), options: new JsonSerializerOptions(JsonSerializerDefaults.Web));
        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancel);
        }
        catch (HttpRequestException ex)
        {
            throw new UserError($"Couldn't reach {_http.BaseAddress}: {ex.Message}");
        }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new UserError($"{_http.BaseAddress} took too long to answer.");
        }
        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                return;
            }
            string? message = null;
            try
            {
                message = JsonSerializer.Deserialize<Answer>(await response.Content.ReadAsStringAsync(cancel), new JsonSerializerOptions(JsonSerializerDefaults.Web))?.Message;
            }
            catch (JsonException)
            {
                // Not JSON: the status code says enough.
            }
            throw new UserError(message ?? $"The site answered {(int)response.StatusCode} {response.ReasonPhrase}.", (int)response.StatusCode);
        }
    }

    public sealed record RaidState(string Client, string Logger, List<RaidMember> Members);

    public sealed record RaidAnswer(bool Recording, string Message);

    /// <summary>The raid the character is in, from Zeal: names, levels and classes. Sent while sending live.</summary>
    public async Task<RaidAnswer> SendRaidAsync(string logger, List<RaidMember> members, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/combat/raid-state");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);
        request.Headers.Add("X-Parchies-Client", ClientName);
        request.Content = JsonContent.Create(new RaidState(ClientName, logger, members), options: new JsonSerializerOptions(JsonSerializerDefaults.Web));

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cancel);
        }
        catch (HttpRequestException ex)
        {
            throw new UserError($"Couldn't reach {_http.BaseAddress}: {ex.Message}");
        }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new UserError($"{_http.BaseAddress} took too long to answer.");
        }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancel);
            RaidAnswer? answer = null;
            try
            {
                answer = JsonSerializer.Deserialize<RaidAnswer>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            }
            catch (JsonException)
            {
                // Not JSON: the status code says enough.
            }
            if (response.IsSuccessStatusCode && answer?.Message != null)
            {
                return answer;
            }
            throw new UserError(answer?.Message ?? $"The site answered {(int)response.StatusCode} {response.ReasonPhrase}.", (int)response.StatusCode);
        }
    }

    /// <summary>Every raid night the site knows of, oldest first (no key needed, but it's sent anyway).</summary>
    public async Task<List<RaidNight>> RaidNightsAsync(CancellationToken cancel = default)
    {
        try
        {
            var nights = await _http.GetFromJsonAsync<List<RaidNight>>("api/combat/raid-nights", cancel) ?? [];
            return nights.Where(n => n.To > n.From).OrderBy(n => n.From).ToList();
        }
        catch (HttpRequestException ex)
        {
            throw new UserError($"Couldn't get the raid nights from {_http.BaseAddress}: {ex.Message}");
        }
        catch (JsonException)
        {
            throw new UserError($"{_http.BaseAddress} didn't send a list of raid nights.");
        }
    }

    /// <summary>
    /// Splits a span's events into uploads of at most MaxEventsPerUpload, each covering its own part of the span.
    /// A second is never split between two uploads, so their spans don't overlap.
    /// </summary>
    public static List<UploadBody> Split(LogFile log, long from, long to, IReadOnlyList<CombatEvent> events)
    {
        var bodies = new List<UploadBody>();
        var start = 0;
        var spanFrom = from;
        while (true)
        {
            var end = Math.Min(start + MaxEventsPerUpload, events.Count);
            if (end < events.Count)
            {
                // Back up to the start of the second the cut falls in.
                var cutTime = events[end].Time;
                while (end > start && events[end - 1].Time == cutTime)
                {
                    end--;
                }
                if (end == start)
                {
                    // One second with more events than an upload holds: not a real log.
                    throw new UserError("Too many events in one second to upload.");
                }
            }

            var spanTo = end < events.Count ? events[end].Time : to;
            bodies.Add(new UploadBody
            {
                Client = ClientName,
                Logger = log.Character,
                Server = log.Server,
                From = spanFrom,
                To = spanTo,
                Events = events.Skip(start).Take(end - start).ToList()
            });
            if (end >= events.Count)
            {
                return bodies;
            }
            start = end;
            spanFrom = spanTo;
        }
    }

    public void Dispose() => _http.Dispose();
}
