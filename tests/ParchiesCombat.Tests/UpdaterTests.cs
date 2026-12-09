using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using ParchiesCombat;

namespace ParchiesCombat.Tests;

public sealed class UpdaterTests : IDisposable
{
    readonly string _folder = Directory.CreateTempSubdirectory("parchies-update-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    static ClientRelease Release(string version, bool rollback = false) => new(version, null, null, null, rollback);

    [Fact]
    public void It_moves_only_to_a_newer_version_unless_rolling_back()
    {
        var current = new Version(0, 6, 0);
        Assert.True(Updater.ShouldMoveTo(Release("0.6.1"), current));
        Assert.True(Updater.ShouldMoveTo(Release("0.10.0"), current));
        Assert.False(Updater.ShouldMoveTo(Release("0.6.0"), current));
        Assert.False(Updater.ShouldMoveTo(Release("0.5.0"), current));
        Assert.True(Updater.ShouldMoveTo(Release("0.5.0", rollback: true), current));
        Assert.False(Updater.ShouldMoveTo(Release("0.6.0", rollback: true), current));
        Assert.False(Updater.ShouldMoveTo(Release("rubbish"), current));
    }

    [Fact]
    public async Task It_never_downloads_from_anywhere_but_GitHub()
    {
        var exe = Path.Combine(_folder, "app.exe");
        await File.WriteAllTextAsync(exe, "old");
        var error = await Assert.ThrowsAsync<UserError>(() =>
            Updater.InstallAsync(new ReleaseDownload("https://example.com/app.exe", "00"), exe, _ => { }));
        Assert.Contains("github.com/Empirisoft/parchies-combat", error.Message);
        Assert.Equal("old", await File.ReadAllTextAsync(exe));
    }

    [Fact]
    public async Task A_good_download_takes_the_exes_place_and_keeps_the_old_one()
    {
        var newBytes = "new exe"u8.ToArray();
        await using var server = Serve(newBytes);
        var exe = Path.Combine(_folder, "app.exe");
        await File.WriteAllTextAsync(exe, "old exe");

        await Updater.InstallAsync(new ReleaseDownload(server.Url + "app.exe", Convert.ToHexString(SHA256.HashData(newBytes))), exe, _ => { },
            downloadsFrom: server.Url);

        Assert.Equal("new exe", await File.ReadAllTextAsync(exe));
        Assert.Equal("old exe", await File.ReadAllTextAsync(Updater.PreviousPath(exe)));
        Assert.False(File.Exists(exe + ".download"));
    }

    [Fact]
    public async Task A_download_that_doesnt_match_its_fingerprint_changes_nothing()
    {
        await using var server = Serve("tampered"u8.ToArray());
        var exe = Path.Combine(_folder, "app.exe");
        await File.WriteAllTextAsync(exe, "old exe");

        await Assert.ThrowsAsync<UserError>(() =>
            Updater.InstallAsync(new ReleaseDownload(server.Url + "app.exe", Convert.ToHexString(SHA256.HashData("new exe"u8.ToArray()))), exe, _ => { },
                downloadsFrom: server.Url));

        Assert.Equal("old exe", await File.ReadAllTextAsync(exe));
        Assert.False(File.Exists(Updater.PreviousPath(exe)));
        Assert.False(File.Exists(exe + ".download"));
    }

    /// <summary>A local server that answers every request with the same bytes.</summary>
    static Server Serve(byte[] bytes)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var listener = new HttpListener();
        var url = $"http://localhost:{port}/";
        listener.Prefixes.Add(url);
        listener.Start();
        var serving = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                try
                {
                    var context = await listener.GetContextAsync();
                    await context.Response.OutputStream.WriteAsync(bytes);
                    context.Response.Close();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }
            }
        });
        return new Server(url, listener, serving);
    }

    sealed record Server(string Url, HttpListener Listener, Task Serving) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Listener.Stop();
            await Serving;
        }
    }
}
