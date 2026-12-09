namespace ParchiesCombat.Gui;

/// <summary>
/// Exactly what would be sent, in plain words: pick a raid night (or the last few hours) on the left, see its
/// events on the right. "Save the exact upload" writes the upload itself, as it would go to the site.
/// </summary>
public sealed class PreviewForm : Form
{
    /// <summary>One upload's worth: a raid night from one log, or the last few hours.</summary>
    public sealed record Group(string Title, LogFile Log, long From, long To, List<CombatEvent> Events)
    {
        public override string ToString() => $"{Title}: {Events.Count:N0}";
    }

    const int MaxLines = 5_000;

    readonly ListBox _groups = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    readonly TextBox _events = new()
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill,
        Font = new Font("Consolas", 9f), BackColor = SystemColors.Window
    };
    readonly Label _summary = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
    readonly Button _save = new() { Text = "Save the exact upload…", AutoSize = true };

    public PreviewForm(IReadOnlyList<Group> groups)
    {
        Text = "What would be sent";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(1000, 620);
        StartPosition = FormStartPosition.CenterParent;

        var intro = new Label
        {
            Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8),
            Text = "Everything below is all that would be sent: combat facts from your log, in plain words. No chat, " +
                   "and nothing outside these times. Nothing has been sent."
        };

        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 330 };
        split.Panel1.Controls.Add(_groups);
        var right = new Panel { Dock = DockStyle.Fill };
        right.Controls.Add(_events);
        right.Controls.Add(_summary);
        split.Panel2.Controls.Add(right);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.OK };
        buttons.Controls.Add(close);
        buttons.Controls.Add(_save);
        AcceptButton = close;

        Controls.Add(split);
        Controls.Add(buttons);
        Controls.Add(intro);

        foreach (var group in groups)
        {
            _groups.Items.Add(group);
        }
        _groups.SelectedIndexChanged += (_, _) => ShowGroup();
        _save.Click += (_, _) => Save();
        if (groups.Count > 0)
        {
            _groups.SelectedIndex = 0;
        }
        else
        {
            _summary.Text = "Nothing to send: no combat in your logs from the last 4 hours or Parchies' raid nights.";
            _save.Enabled = false;
        }
    }

    Group? Selected => _groups.SelectedItem as Group;

    void ShowGroup()
    {
        if (Selected is not { } group)
        {
            return;
        }
        var kinds = string.Join(", ", group.Events.GroupBy(e => e.Kind).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count():N0}"));
        _summary.Text = $"{group.Events.Count:N0} events from {group.Log.Character}'s log: {kinds}" +
                        (group.Events.Count > MaxLines ? $". The first {MaxLines:N0} are shown." : ".");
        _events.Text = string.Join(Environment.NewLine, group.Events.Take(MaxLines).Select(EventText.Line));
        _save.Enabled = group.Events.Count > 0;
    }

    void Save()
    {
        if (Selected is not { } group)
        {
            return;
        }
        using var dialog = new SaveFileDialog { FileName = "preview.json", Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        using var file = File.Create(dialog.FileName);
        foreach (var body in Uploader.Split(group.Log, group.From, group.To, group.Events))
        {
            file.Write(Uploader.Serialise(body));
            file.WriteByte((byte)'\n');
        }
    }
}
