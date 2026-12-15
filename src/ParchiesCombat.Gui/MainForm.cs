using System.Runtime.InteropServices;
using System.Diagnostics;
using Microsoft.Win32;

namespace ParchiesCombat.Gui;

/// <summary>
/// The whole app: save your key, pick your EverQuest folder, and it sends (from then on, as soon as it opens). Past raid nights can be sent too, and
/// Preview shows, in plain words, exactly what would be sent.
/// </summary>
public sealed class MainForm : Form
{
    const string DpsPage = "https://parchies.dungey.com.au/Dps";
    const string SourcePage = "https://github.com/Empirisoft/parchies-combat";

    static readonly Color Maroon = Color.FromArgb(0x5a, 0x0c, 0x33);
    static readonly Color HotPink = Color.FromArgb(0xff, 0x69, 0xb4);
    static readonly Color Good = Color.FromArgb(0x1e, 0x7b, 0x34);
    static readonly Color Bad = Color.FromArgb(0xb0, 0x20, 0x30);

    readonly Settings _settings;

    readonly TextBox _keyBox = new() { UseSystemPasswordChar = true, Dock = DockStyle.Fill, PlaceholderText = "Paste your key from the DPS page (pc_...)" };
    readonly Button _saveKey = new() { Text = "Save key", AutoSize = true };
    readonly Label _keyStatus = new() { AutoSize = true };

    readonly TextBox _folderBox = new() { Dock = DockStyle.Fill, PlaceholderText = @"C:\EverQuest, or C:\EverQuest\eqlog_Name_pq.proj.txt" };
    readonly Button _browse = new() { Text = "Folder…", AutoSize = true };
    readonly Button _browseFile = new() { Text = "Log file…", AutoSize = true };
    readonly CheckBox _notBeforeOn = new() { Text = "Don't send anything from before", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
    readonly DateTimePicker _notBefore = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "d MMM yyyy", Width = 130 };
    readonly Label _logStatus = new() { AutoSize = true, MaximumSize = new Size(560, 0) };

    readonly Button _start = new() { Text = "▶  Start sending", Height = 44, Width = 220, Font = new Font("Segoe UI", 12f, FontStyle.Bold) };
    readonly CheckBox _shareZone = new() { Text = "Share my zone with the guild", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
    readonly CheckBox _withWindows = new() { Text = "Start with Windows", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
    readonly Label _sendStatus = new() { AutoSize = true, MaximumSize = new Size(560, 0) };
    readonly Button _backfill = new() { Text = "Send past raid nights…", AutoSize = true };
    readonly Button _preview = new() { Text = "Preview what would be sent…", AutoSize = true };

    readonly TextBox _activity = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        BackColor = SystemColors.Window, Font = new Font("Consolas", 9f)
    };

    readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };

    /// <summary>The warning card under the header, shown while EverQuest is running but not logging.</summary>
    readonly Label _noLogging = new()
    {
        AutoSize = true, Dock = DockStyle.Fill, Visible = false, BackColor = Color.FromArgb(255, 193, 7), ForeColor = Color.Black,
        Font = new Font("Segoe UI", 11f, FontStyle.Bold), Padding = new Padding(12, 10, 12, 10), Margin = new Padding(10, 10, 10, 0)
    };
    readonly System.Windows.Forms.Timer _loggingTimer = new() { Interval = 5000 };
    readonly Dictionary<string, long> _logSizes = new(StringComparer.OrdinalIgnoreCase);
    DateTime? _logGrewUtc;
    DateTime? _gameSeenUtc;

    CancellationTokenSource? _stop;
    Task? _watching;
    LogWatcher? _watcher;
    Uploader? _uploader;
    bool _busy;
    bool _closeWhenStopped;

    public MainForm(bool justUpdated = false, bool minimized = false)
    {
        _settings = Settings.Load();

        Text = "Parchies Combat";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(640, 700);
        MinimumSize = new Size(560, 600);
        if (minimized)
        {
            WindowState = FormWindowState.Minimized;
        }
        StartPosition = FormStartPosition.CenterScreen;

        Controls.Add(BuildLayout());

        _saveKey.Click += (_, _) => SaveKey();
        _keyBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                SaveKey();
                e.SuppressKeyPress = true;
            }
        };
        _keyBox.TextChanged += (_, _) => KeyTyped();
        _browse.Click += (_, _) => BrowseFolder();
        _browseFile.Click += (_, _) => BrowseFile();
        _notBeforeOn.CheckedChanged += (_, _) => NotBeforeChanged();
        _notBefore.ValueChanged += (_, _) => NotBeforeChanged();
        _shareZone.CheckedChanged += (_, _) => ShareZoneChanged();
        _folderBox.Leave += (_, _) => FolderChanged();
        _start.Click += async (_, _) => await StartOrStop();
        _backfill.Click += async (_, _) => await SendPastRaids();
        _preview.Click += async (_, _) => await Preview();
        _tick.Tick += (_, _) => ShowSending();
        _loggingTimer.Tick += (_, _) => CheckLogging();
        _loggingTimer.Start();
        FormClosing += OnClosing;

        _keyBox.Text = _settings.Key ?? "";
        _folderBox.Text = _settings.EverQuestFolder ?? FindEverQuest() ?? "";
        _loadingNotBefore = true;
        if (DateTime.TryParseExact(_settings.NotBefore, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var notBefore))
        {
            _notBefore.Value = notBefore;
            _notBeforeOn.Checked = true;
        }
        else
        {
            _notBefore.Value = new DateTime(DateTime.Today.Year, 1, 1);
        }
        _notBefore.Enabled = _notBeforeOn.Checked;
        _shareZone.Checked = _settings.ShareZone;
        _withWindows.Checked = StartsWithWindows();
        if (_withWindows.Checked)
        {
            SetStartWithWindows(true); // the app may have been moved since
        }
        _withWindows.CheckedChanged += (_, _) => SetStartWithWindows(_withWindows.Checked);
        _loadingNotBefore = false;
        ShowKey();
        FolderChanged();
        ShowSending();
        Report($"{Uploader.ClientName} ready. Combat, your zone and your raid list only: chat is never kept or sent.");
        if (justUpdated && Updater.ExePath is { } exe)
        {
            Report($"Updated to {Updater.Current}. The version before is kept beside it as {Path.GetFileName(Updater.PreviousPath(exe))}.");
        }

        // Checks for an update when it opens, then every few hours while it's open.
        // Then, set up already, it starts sending by itself.
        Shown += async (_, _) =>
        {
            await CheckForUpdate();
            await StartIfReady();
        };
        _updateTimer.Tick += async (_, _) => await CheckForUpdate();
        _updateTimer.Start();
    }

    /// <summary>With a key and logs, sending starts without being asked: nobody has to remember before a raid.</summary>
    async Task StartIfReady()
    {
        if (_watching != null || _busy || string.IsNullOrWhiteSpace(_settings.Key))
        {
            return;
        }
        var path = _folderBox.Text.Trim();
        try
        {
            if (!(Directory.Exists(path) || File.Exists(path)) || LogFile.AllAt(path).Count == 0)
            {
                return;
            }
        }
        catch (UserError)
        {
            return; // the folder's status line already says what's wrong
        }
        await StartOrStop();
    }

    // ---------- Start with Windows ----------

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "ParchiesCombat";

    static bool StartsWithWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(RunName) != null;
    }

    void SetStartWithWindows(bool on)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on)
            {
                key.SetValue(RunName, $"\"{Application.ExecutablePath}\" --minimized");
            }
            else
            {
                key.DeleteValue(RunName, throwOnMissingValue: false);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Report($"Couldn't change what starts with Windows: {ex.Message}");
        }
    }

    /// <summary>Tall enough for every section and a readable activity list, whatever the screen's scaling.</summary>
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var scale = DeviceDpi / 96f;
        var screen = Screen.FromControl(this).WorkingArea;
        var height = Math.Min((int)(820 * scale), screen.Height - (Height - ClientSize.Height));
        ClientSize = new Size(Math.Min((int)(640 * scale), screen.Width), height);
        Location = new Point(screen.Left + (screen.Width - Width) / 2, screen.Top + (screen.Height - Height) / 2);
    }

    // ---------- Updates ----------

    const string ReleasesPage = "https://github.com/Empirisoft/parchies-combat/releases/latest";

    readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 3 * 60 * 60 * 1000 };

    /// <summary>The release Parchies says to move to, once found.</summary>
    ClientRelease? _update;

    /// <summary>A version the person said "later" to: not asked about again while the app stays open.</summary>
    string? _declined;

    async Task CheckForUpdate()
    {
        // Not kept waiting long: at launch, sending starts after this.
        using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var release = await Updater.CheckAsync(_settings.Server, quick.Token);
        if (release == null || !Updater.ShouldMoveTo(release, Updater.Current))
        {
            return;
        }
        var first = _update?.Version != release.Version;
        _update = release;
        if (_watching != null)
        {
            // Never in the middle of a raid: it asks once sending stops.
            if (first)
            {
                Report($"Version {release.Version} is out. You'll be asked about updating when you stop sending.");
            }
            return;
        }
        await OfferUpdate();
    }

    async Task OfferUpdate()
    {
        if (_update is not { } release || _declined == release.Version || _busy || _watching != null)
        {
            return;
        }
        var exe = Updater.ExePath;
        if (exe == null || release.Gui == null)
        {
            Report($"Version {release.Version} is out: download it from {ReleasesPage}");
            return;
        }

        var what = release.Rollback ? $"Parchies is moving everyone back to version {release.Version}." : $"Parchies Combat {release.Version} is out.";
        var answer = MessageBox.Show(this,
            $"{what}\n\n{release.Notes}\n\nUpdate now? It takes a few seconds and starts the app again. Your key and settings stay, " +
            "and this version is kept beside it, in case.",
            "Update Parchies Combat", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes)
        {
            _declined = release.Version;
            Report($"Not updating to {release.Version} for now. It'll ask again next time the app opens.");
            return;
        }

        var installed = false;
        await Busy(async () =>
        {
            await Updater.InstallAsync(release.Gui, exe, message => BeginInvoke(() => Report(message)));
            installed = true;
        });
        if (installed)
        {
            // Settings are already saved; it ends at once, with nothing more loaded from the swapped exe.
            Updater.Restart(exe);
        }
    }

    // ---------- Layout ----------

    Control BuildLayout()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(0) };
        // The one column is the window's width: nothing inside may push past its right edge.
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Header, in Parchies' colours
        var header = new Panel { Dock = DockStyle.Fill, BackColor = Maroon, Height = 74, Margin = new Padding(0) };
        header.Controls.Add(new Label
        {
            Text = "Shares your combat, zone and raid list with Parchies. Never your chat.",
            ForeColor = Color.White, AutoSize = true, Location = new Point(14, 46)
        });
        header.Controls.Add(new Label
        {
            Text = "🐷 Parchies Combat", ForeColor = HotPink, AutoSize = true, Location = new Point(10, 8),
            Font = new Font("Segoe UI", 16f, FontStyle.Bold)
        });
        root.Controls.Add(header);

        // The warning card keeps its own row: a hidden control would otherwise let the rows below move up into the wrong styles.
        var warning = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = new Padding(0) };
        warning.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        warning.Controls.Add(_noLogging);
        root.Controls.Add(warning);

        // 1. Key
        var getKey = Link("Get your key on the DPS page", DpsPage);
        root.Controls.Add(Group("1.  Your upload key", Row(_keyBox, _saveKey), Flow(_keyStatus, getKey)));

        // 2. Folder
        var browse = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        browse.Controls.Add(_browse);
        browse.Controls.Add(_browseFile);
        var notBefore = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 2, 0, 0) };
        notBefore.Controls.Add(_notBeforeOn);
        notBefore.Controls.Add(_notBefore);
        notBefore.Controls.Add(new Label { Text = "(logs from before you raided with the guild)", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(6, 6, 0, 0) });
        root.Controls.Add(Group("2.  Your logs", Row(_folderBox, browse), _logStatus, notBefore));

        // 3. Send
        var buttons = Flow(_backfill, _preview);
        var shareZone = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 2, 0, 0) };
        shareZone.Controls.Add(_shareZone);
        shareZone.Controls.Add(new Label { Text = "(while sending, so raid tools can follow you as you zone)", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(6, 6, 0, 0) });
        var withWindows = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 2, 0, 0) };
        withWindows.Controls.Add(_withWindows);
        withWindows.Controls.Add(new Label { Text = "(minimised; sending starts whenever the app opens)", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(6, 6, 0, 0) });
        root.Controls.Add(Group("3.  Send your combat", Flow(_start, _sendStatus), shareZone, withWindows, buttons));

        // Activity
        var activity = new GroupBox { Text = "What it's doing", Dock = DockStyle.Fill, Padding = new Padding(8) };
        activity.Controls.Add(_activity);
        root.Controls.Add(activity);

        // Footer
        var version = new Label { Text = "v" + Uploader.ClientName.Split('/')[1], AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(12, 6, 3, 3) };
        root.Controls.Add(Flow(Link("What is sent, and what never is", DpsPage), Link("Source code", SourcePage), version));

        return root;
    }

    static GroupBox Group(string title, params Control[] rows)
    {
        var box = new GroupBox { Text = title, Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(10, 6, 10, 8), Margin = new Padding(10, 8, 10, 0) };
        box.Font = new Font(SystemFonts.MessageBoxFont ?? DefaultFont, FontStyle.Bold);
        var stack = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1 };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var row in rows)
        {
            row.Font = DefaultFont;
            stack.Controls.Add(row);
        }
        box.Controls.Add(stack);
        return box;
    }

    static TableLayoutPanel Row(Control fill, Control fixedWidth)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0) };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(fill);
        row.Controls.Add(fixedWidth);
        return row;
    }

    static FlowLayoutPanel Flow(params Control[] controls)
    {
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 4, 0, 0) };
        foreach (var control in controls)
        {
            if (control is Label)
            {
                control.Margin = new Padding(3, 8, 12, 3);
            }
            flow.Controls.Add(control);
        }
        return flow;
    }

    static LinkLabel Link(string text, string url)
    {
        var link = new LinkLabel { Text = text, AutoSize = true, LinkColor = Maroon };
        link.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return link;
    }

    // ---------- 1. Key ----------

    /// <summary>A key, found anywhere in what was pasted (say the whole "parchies-combat setup pc_…" line).</summary>
    static readonly System.Text.RegularExpressions.Regex KeyIn = new(@"pc_[A-Za-z0-9_\-]{20,}");

    /// <summary>Saves the key as soon as one is pasted in, with no need to press Save.</summary>
    void KeyTyped()
    {
        if (KeyIn.Match(_keyBox.Text) is { Success: true } found && found.Value != _settings.Key)
        {
            SaveKey();
        }
    }

    void SaveKey()
    {
        if (KeyIn.Match(_keyBox.Text) is not { Success: true } found)
        {
            Status(_keyStatus, "That doesn't look like a key: it starts with pc_. Copy it from the DPS page.", Bad);
            return;
        }
        var key = found.Value;
        _settings.Key = key;
        _settings.Save();
        if (_keyBox.Text != key)
        {
            _keyBox.Text = key;
        }
        _uploader?.Dispose();
        _uploader = null;
        ShowKey();
        Report("Key saved.");
    }

    void ShowKey()
    {
        if (string.IsNullOrWhiteSpace(_settings.Key))
        {
            Status(_keyStatus, "No key yet.", Bad);
        }
        else
        {
            Status(_keyStatus, $"✔ Saved ({_settings.Key[..Math.Min(7, _settings.Key.Length)]}…)", Good);
        }
    }

    // ---------- 2. Folder ----------

    /// <summary>The folder or file the box names now: a folder, its own folder for a log file.</summary>
    string StartFolder()
    {
        var path = _folderBox.Text.Trim();
        return File.Exists(path) ? Path.GetDirectoryName(path)! : Directory.Exists(path) ? path : "";
    }

    void BrowseFolder()
    {
        using var dialog = new FolderBrowserDialog { Description = "Your EverQuest folder (every character's log in it is sent)", UseDescriptionForTitle = true };
        if (StartFolder().Length > 0)
        {
            dialog.InitialDirectory = StartFolder();
        }
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _folderBox.Text = dialog.SelectedPath;
            FolderChanged();
        }
    }

    void BrowseFile()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Your log file (only this one is sent)",
            Filter = "EverQuest logs (eqlog_*.txt)|eqlog_*.txt|All text files (*.txt)|*.txt",
            CheckFileExists = true
        };
        if (StartFolder().Length > 0)
        {
            dialog.InitialDirectory = StartFolder();
        }
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _folderBox.Text = dialog.FileName;
            FolderChanged();
        }
    }

    void FolderChanged()
    {
        var path = _folderBox.Text.Trim();
        if (path.Length == 0 || (!Directory.Exists(path) && !File.Exists(path)))
        {
            Status(_logStatus, path.Length == 0 ? "Choose your EverQuest folder, or one log file." : "Can't find that folder or file.", Bad);
            return;
        }

        List<LogFile> logs;
        try
        {
            logs = LogFile.AllAt(path);
        }
        catch (UserError ex)
        {
            Status(_logStatus, ex.Message, Bad);
            return;
        }
        if (_settings.EverQuestFolder != path)
        {
            _settings.EverQuestFolder = path;
            _settings.Save();
        }

        if (logs.Count == 0)
        {
            Status(_logStatus, "No logs here yet. In game, type /log on (and leave it on). Or pick your log file.", Bad);
            return;
        }
        if (File.Exists(path))
        {
            Status(_logStatus, $"✔ Only {logs[0].Character}'s log (written {Ago(logs[0].LastWrittenUtc)}).", Good);
            return;
        }
        var names = string.Join(", ", logs.Take(6).Select(l => $"{l.Character} ({Ago(l.LastWrittenUtc)})"));
        Status(_logStatus, $"✔ Every log here: {names}{(logs.Count > 6 ? $" and {logs.Count - 6} more" : "")}. To send only one, pick it with Log file….", Good);
    }

    /// <summary>
    /// The EverQuest folder: this exe's own folder if it's in one, otherwise a usual place, or null. A folder with
    /// logs in it wins over one that only has the game (an old install, say).
    /// </summary>
    static string? FindEverQuest()
    {
        static bool HasLogs(string folder) => Directory.Exists(folder) && LogFile.AllIn(folder).Count > 0;
        static bool HasGame(string folder) => File.Exists(Path.Combine(folder, "eqgame.exe"));

        var candidates = new List<string> { AppContext.BaseDirectory.TrimEnd('\\') };
        foreach (var root in new[] { @"C:\", @"D:\" })
        {
            foreach (var name in new[] { "EverQuest", "EQ", "TAKP", "Quarm", "Project Quarm", "ProjectQuarm" })
            {
                candidates.Add(Path.Combine(root, name));
            }
            var games = Path.Combine(root, "Games");
            if (Directory.Exists(games))
            {
                // Up to three folders down, e.g. C:\Games\EverQuest Titanium\TAKP PC V2.2\TAKPv22
                candidates.AddRange(SafeFolders(games).SelectMany(a => SafeFolders(a).Prepend(a)).SelectMany(b => SafeFolders(b).Prepend(b)));
            }
        }
        return candidates.Where(HasLogs).OrderByDescending(f => LogFile.AllIn(f)[0].LastWrittenUtc).FirstOrDefault()
            ?? candidates.FirstOrDefault(HasGame);
    }

    static IEnumerable<string> SafeFolders(string folder)
    {
        try
        {
            return Directory.GetDirectories(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    bool _loadingNotBefore;

    /// <summary>Saves the "don't send before" date. The uploader is made again so it keeps to the new date.</summary>
    void NotBeforeChanged()
    {
        _notBefore.Enabled = _notBeforeOn.Checked;
        if (_loadingNotBefore)
        {
            return;
        }
        _settings.NotBefore = _notBeforeOn.Checked ? _notBefore.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : null;
        _settings.Save();
        // A new uploader picks the date up. One already sending live keeps the old date until it's restarted.
        _uploader = null;
        Report((_settings.NotBefore is not null ? $"Nothing from before {_notBefore.Value:d MMM yyyy} will be sent." : "Sending from any date.")
               + (_watcher != null ? " Stop and start sending for it to apply to live sending." : ""));
    }

    /// <summary>Saves "share my zone". Like the date, live sending picks it up when it's next started.</summary>
    void ShareZoneChanged()
    {
        if (_loadingNotBefore)
        {
            return;
        }
        _settings.ShareZone = _shareZone.Checked;
        _settings.Save();
        _uploader = null;
        Report((_settings.ShareZone ? "Your zone will be shared with the guild while sending." : "Your zone won't be sent, live or in uploads.")
               + (_watcher != null ? " Stop and start sending for it to apply to live sending." : ""));
    }

    // ---------- Is EverQuest logging? ----------

    void CheckLogging()
    {
        var games = Process.GetProcessesByName("eqgame");
        try
        {
            if (games.Length == 0)
            {
                (_gameSeenUtc, _logGrewUtc) = (null, null);
                _logSizes.Clear();
                _noLogging.Visible = false;
                return;
            }
            var now = DateTime.UtcNow;
            _gameSeenUtc ??= now;

            var path = _folderBox.Text.Trim();
            var logs = path.Length > 0 ? LogFile.AllAt(path) : [];
            DateTime? written = null;
            foreach (var log in logs)
            {
                // The size too: Windows can be slow to move the time on a file that's held open.
                var size = log.Length;
                if (_logSizes.TryGetValue(log.Path, out var before) && size > before)
                {
                    _logGrewUtc = now;
                }
                _logSizes[log.Path] = size;
                if (written is null || log.LastWrittenUtc > written)
                {
                    written = log.LastWrittenUtc;
                }
            }
            if (_logGrewUtc > (written ?? DateTime.MinValue))
            {
                written = _logGrewUtc;
            }

            var off = LoggingCheck.LooksOff(StartedUtc(games), written, _gameSeenUtc.Value, now);
            if (off && !_noLogging.Visible)
            {
                Report("EverQuest isn't writing to your log: nothing is being sent. In game, type /log on.");
                Flash();
            }
            else if (!off && _noLogging.Visible)
            {
                Report("Your log is being written again.");
            }
            _noLogging.Text = "⚠  LOGGING LOOKS OFF: none of your combat is being sent.\r\nIn EverQuest, type  /log on\r\nAlready on? Check the folder under 2. Your logs.";
            _noLogging.Visible = off;
        }
        catch (Exception ex) when (ex is UserError or IOException or UnauthorizedAccessException)
        {
            // Can't look just now: the next check will.
        }
        finally
        {
            foreach (var game in games)
            {
                game.Dispose();
            }
        }
    }

    /// <summary>When the earliest running EverQuest started, or null if Windows won't say (it runs as administrator).</summary>
    static DateTime? StartedUtc(Process[] games)
    {
        try
        {
            return games.Min(g => g.StartTime.ToUniversalTime());
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Flashes the taskbar button until the window is looked at: the app is often minimised.</summary>
    void Flash()
    {
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = Handle, Flags = 2 | 12, Count = uint.MaxValue };
        FlashWindowEx(ref info);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool FlashWindowEx(ref FlashInfo info);

    // ---------- 3. Send ----------

    /// <summary>The uploader for the saved key, or null (and a message) if there's no key.</summary>
    Uploader? GetUploader()
    {
        if (string.IsNullOrWhiteSpace(_settings.Key))
        {
            Status(_keyStatus, "Save your key first (step 1).", Bad);
            _keyBox.Focus();
            return null;
        }
        return _uploader ??= new Uploader(_settings);
    }

    /// <summary>The folder or log file, if it has logs; otherwise null and a message.</summary>
    string? Folder()
    {
        FolderChanged();
        var path = _folderBox.Text.Trim();
        try
        {
            if ((Directory.Exists(path) || File.Exists(path)) && LogFile.AllAt(path).Count > 0)
            {
                return path;
            }
        }
        catch (UserError)
        {
            // FolderChanged has said what's wrong.
        }
        _folderBox.Focus();
        return null;
    }

    async Task StartOrStop()
    {
        if (_watching != null)
        {
            _stop?.Cancel();
            _start.Enabled = false;
            _start.Text = "Stopping…";
            return;
        }

        var uploader = GetUploader();
        var folder = Folder();
        if (uploader == null || folder == null)
        {
            return;
        }

        _stop = new CancellationTokenSource();
        _watcher = new LogWatcher(folder, uploader, TimeSpan.FromSeconds(30), message => BeginInvoke(() => Report(message)));
        _start.Text = "■  Stop sending";
        _backfill.Enabled = _preview.Enabled = _browse.Enabled = _browseFile.Enabled = _saveKey.Enabled = false;
        Report("Started. New combat is sent every 30 seconds while you play.");
        _tick.Start();

        var stop = _stop.Token;
        var watcher = _watcher;
        _watching = Task.Run(() => watcher.RunAsync(stop));
        try
        {
            await _watching;
            Report($"Stopped. {watcher.EventsSent:N0} events sent.");
        }
        catch (UserError ex)
        {
            Report(ex.Message);
            MessageBox.Show(this, ex.Message, "Parchies Combat", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _tick.Stop();
            _watching = null;
            _start.Enabled = true;
            _start.Text = "▶  Start sending";
            _backfill.Enabled = _preview.Enabled = _browse.Enabled = _browseFile.Enabled = _saveKey.Enabled = true;
            ShowSending();
            if (_closeWhenStopped)
            {
                Close();
            }
            else if (_update != null)
            {
                BeginInvoke(async () => await OfferUpdate());
            }
        }
    }

    void ShowSending()
    {
        if (_watching == null || _watcher == null)
        {
            Status(_sendStatus, "Not sending. Press Start sending.", SystemColors.ControlText);
            return;
        }
        var last = _watcher.LastSentUtc is { } t ? $", last at {t.ToLocalTime():HH:mm:ss}" : "";
        var who = _watcher.Characters.Count > 0 ? $" from {string.Join(", ", _watcher.Characters)}" : "";
        Status(_sendStatus, $"● Sending: {_watcher.EventsSent:N0} events sent{who}{last}.", Good);
    }

    async Task SendPastRaids()
    {
        var uploader = GetUploader();
        var folder = Folder();
        if (uploader == null || folder == null)
        {
            return;
        }

        // Says what it will read before reading any of it: old logs can be hundreds of MB each.
        var logs = LogFile.ForBackfill(folder);
        var fresh = logs.Where(l => !Backfill.SentBefore(l, _settings)).ToList();
        var archives = fresh.Count(l => l.IsArchive);
        var skipped = logs.Count - fresh.Count;
        var megabytes = fresh.Sum(l => l.Length) / 1_048_576.0;
        var what = $"{fresh.Count - archives} live log(s)" + (archives > 0 ? $" and {archives} old rotated-out log(s)" : "") +
                   $", {megabytes:N0} MB in all" + (skipped > 0 ? $" ({skipped} old log(s) sent before are skipped)" : "");
        var answer = MessageBox.Show(this,
            $"This reads {what}, and sends the combat from the raid nights Parchies knows of.\n\n" +
            "Only combat inside those raid nights is sent; nothing else from your logs. Sending a night again " +
            "replaces it, so this is safe to repeat. Big logs take a while: you can keep playing.\n\n" +
            (_settings.NotBefore != null
                ? $"Nothing from before {_notBefore.Value:d MMM yyyy} is sent (your \"don't send\" date).\n\n"
                : "Logs from before you raided with the guild? Tick \"Don't send anything from before\" first.\n\n") +
            "Go ahead?",
            "Send past raid nights", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes)
        {
            return;
        }

        await Busy(async () =>
        {
            Report("Asking Parchies for its raid nights…");
            var nights = await uploader.RaidNightsAsync();
            Report($"Parchies knows {nights.Count:N0} raid nights.");
            var result = await Task.Run(() => Backfill.RunAsync(fresh, nights, uploader, _settings, again: false,
                message => BeginInvoke(() => Report(message))));
            var earliest = result.Earliest is { } t ? $" The earliest was from {DateTimeOffset.FromUnixTimeSeconds(t).ToLocalTime():d MMM yyyy}." : "";
            Report($"Past raids done: {result.Nights:N0} raid nights, {result.Events:N0} events sent from {result.Logs} log(s).{earliest}");
        });
    }

    /// <summary>The combat in the folder's logs on Parchies' raid nights, or null if it couldn't be found.</summary>
    async Task<List<NightCombat>?> FindPastRaids()
    {
        var uploader = GetUploader();
        var folder = Folder();
        if (uploader == null || folder == null)
        {
            return null;
        }

        List<NightCombat>? found = null;
        await Busy(async () =>
        {
            Report("Asking Parchies for its raid nights…");
            var nights = await uploader.RaidNightsAsync();
            Report($"Parchies knows {nights.Count:N0} raid nights. Reading your logs (big logs take a little while)…");
            found = await Task.Run(() => LogFile.AllAt(folder).SelectMany(log => Backfill.Find(log, nights)).ToList());
        });
        return found;
    }

    async Task Preview()
    {
        var found = await FindPastRaids();
        if (found == null)
        {
            return;
        }

        // The last four hours of the most recent log, too: what Start would have been sending.
        var log = LogFile.AllAt(_folderBox.Text.Trim()).FirstOrDefault();
        var groups = new List<PreviewForm.Group>();
        if (log != null)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 1;
            var recent = await Task.Run(() => log.Read(now - 4 * 3600, now));
            groups.Add(new PreviewForm.Group($"The last 4 hours ({log.Character})", log, now - 4 * 3600, now, recent.Events));
        }
        groups.AddRange(found.OrderByDescending(n => n.Night.From)
            .Select(n => new PreviewForm.Group($"{n.Night.Date}  {n.Log.Character}  ({n.Night.Name})", n.Log, n.Night.From, n.Night.To, n.Events)));

        // With "share my zone" off, zones aren't sent, so they aren't shown either.
        if (!_settings.ShareZone)
        {
            groups = groups.Select(g => g with { Events = g.Events.Where(e => e.Kind != EventKind.Zone).ToList() }).ToList();
        }

        using var preview = new PreviewForm(groups);
        preview.ShowDialog(this);
    }

    async Task Busy(Func<Task> work)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        UseWaitCursor = true;
        _start.Enabled = _backfill.Enabled = _preview.Enabled = false;
        try
        {
            await work();
        }
        catch (UserError ex)
        {
            Report(ex.Message);
            MessageBox.Show(this, ex.Message, "Parchies Combat", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _busy = false;
            UseWaitCursor = false;
            _start.Enabled = _backfill.Enabled = _preview.Enabled = true;
        }
    }

    // ---------- Odds and ends ----------

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_watching != null)
        {
            // Send what's left before closing.
            e.Cancel = true;
            _closeWhenStopped = true;
            _stop?.Cancel();
            _start.Enabled = false;
            _start.Text = "Stopping…";
            Report("Sending what's left, then closing…");
        }
    }

    void Report(string message)
    {
        _activity.AppendText($"{DateTime.Now:HH:mm:ss}  {message}{Environment.NewLine}");
    }

    static void Status(Label label, string text, Color colour)
    {
        label.Text = text;
        label.ForeColor = colour;
    }

    static string Ago(DateTime utc)
    {
        var span = DateTime.UtcNow - utc;
        return span.TotalMinutes < 2 ? "just now"
            : span.TotalHours < 2 ? $"{span.TotalMinutes:0} minutes ago"
            : span.TotalDays < 2 ? $"{span.TotalHours:0} hours ago"
            : $"{span.TotalDays:0} days ago";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tick.Dispose();
            _stop?.Dispose();
            _uploader?.Dispose();
        }
        base.Dispose(disposing);
    }
}
