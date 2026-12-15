# parchies-combat

The combat log client for **Parchies**, the raid site of the EverQuest guild &lt;The Drift&gt;.

## Why

Every DPS parse is one person's view of the fight. EverQuest only writes the hits that happen near you to your
log, so whoever parses sees part of the raid and misses the rest. No parse is ever the whole story.

Parchies puts everyone's view together. Each raider who runs this client sends the combat lines of their log. The
site lines the logs up and merges them into one agreed set of damage totals. A hit seen by five raiders counts
once. A hit seen by only one still counts. The more raiders send their logs, the closer the totals get to what
really happened.

## What it sends, and what it never does

The client reads your log on your own PC and keeps **only combat**. It checks each line against a short, fixed
list of combat patterns (see [PROTOCOL.md](PROTOCOL.md) and `src/ParchiesCombat/LogParser.cs`), and only lines
that match one exactly are used:

- melee hits by anyone you can see (`Bob slashes a gnoll for 25 points of damage.`)
- spell, proc and damage shield damage (`a gnoll was hit by non-melee for 120 points of damage.`)
- your own DoT ticks, your own spell casts, fizzles, interrupts and resists
- deaths, zone changes (`You have entered Vex Thal.`), and a pet naming its owner (`Konab says 'My leader is Kayly.'`)

While it's sending live, it also tells Parchies **which zone you're in**: as you zone, and every minute or so while
you're playing, so the guild's raid tools (like the CH Chain Builder) can follow you. Parchies shows it only to
logged-in guild members, and stops showing it a few minutes after you stop. Don't want that? Turn off
**Share my zone with the guild** (command line: `parchies-combat setup --share-zone off`). Then no zone is ever
sent, live or in uploads.

With Zeal, while it's sending live, it also tells Parchies **who is in your raid** (names, levels, classes, groups): see
[The raid list](#the-raid-list-with-zeal).

It **never** reads or sends chat from your log: tells, says, guild, group, raid, shouts, channels. Every chat line has a quote mark
in it, and any line with a quote mark is dropped before anything else is checked. The two exceptions are a pet's
"My leader is ..." and "You have entered (zone).", each matched whole. It sends **parsed facts**, never your log lines. The tests in
`tests/` check that chat lines are left out.

Don't take our word for it:

- **Read the code.** It's short. `LogParser.cs` is the whole list of what is kept.
- **Build it yourself** (below) instead of downloading anything.
- **Preview first.** The app's **Preview** (or the command line's `preview`) shows exactly what would be sent, and sends nothing.

## Getting started

1. Log in to Parchies with Discord and claim your main on **My Pig**.
2. On the **DPS** page, get your upload key. It's shown once; keep it like a password. Getting a new one turns the
   old one off.
3. Download **`ParchiesCombat.exe`** from the
   [latest release](https://github.com/Empirisoft/parchies-combat/releases/latest) and run it (64-bit Windows;
   nothing else to install). Or build it yourself (below).

   Windows may say it "protected your PC", because the app isn't signed: choose **More info**, then **Run anyway**.
   To check your download is the published one, compare `Get-FileHash ParchiesCombat.exe` (in PowerShell) with the
   SHA-256 on the release page.

4. Paste your key and press **Save key**.
5. Check **Your logs**: the app finds your EverQuest folder and lists its logs. Use **Folder…** to pick another
   folder, or **Log file…** to send just one log. No logs? Type `/log on` in game and leave it on.
   If EverQuest is running and your log isn't being written, the app shows a yellow warning and flashes in the taskbar.
6. Press **Start sending**. New combat is sent every 30 seconds while you play. From then on the app starts
   sending by itself whenever it opens; tick **Start with Windows** and you never have to think about it.
7. Once, press **Send past raid nights…** to send your old raids (see below). **Preview what would be sent…** shows
   every event first, in plain words, and can save the exact upload.

Logs are only accepted from **your own characters** (your claimed main and its alts on Parchies). Sending the same
time span again replaces what you sent before, so nothing is ever counted twice.

### The raid list (with Zeal)

If you play with [Zeal](https://github.com/CoastalRedwood/Zeal), the app also sends who is in your raid (names,
levels, classes and raid groups) while you're in one. Parchies keeps tonight's roster by it and takes a raid tick every half
hour, so nobody has to push raid dumps by hand. With `/pipeverbose on` in game, it also sends your raid's hit
points the moment they change (the site shows a red pulse on a pig who is hit, and an HP bar), and the mob you have
targeted (the site shows it with what PQDI knows of it). Zeal's feed also carries chat and your position: the app
reads only the raid list (with hit points) and your NPC target out of it, and drops everything else unread.

### Past raid nights

Parchies lists every raid night it knows of: OpenDKP's raids (one per US Eastern date) and its own. A night runs
from 4 pm to 3 am Eastern, widened to cover a Parchies raid's ticks. **Send past raid nights** sends only the
combat inside those windows, one upload per night per character, and nothing else from your logs. Old raids help:
because the totals are agreed by many logs, a log that disagrees with the rest can be set aside.

### The command line

`parchies-combat.exe`, in the same release, does the same from a command prompt:

```
parchies-combat setup <your key>
parchies-combat watch .                    send as you play (Ctrl+C to stop)
parchies-combat backfill . --preview       list the past raid nights in your logs, send nothing
parchies-combat backfill .                 send them
parchies-combat preview . --since 4h       write the exact upload to a file, send nothing
parchies-combat upload . --since 4h        send a span of time
```

`.` means "this folder" (run it from your EverQuest folder); otherwise give the folder, or one log file. Run
`parchies-combat help` for every option.

### Updates

The app checks Parchies for a new version when it opens and every few hours. It asks before updating, never in
the middle of sending (it waits for **Stop**), and restarts itself in a few seconds with your key and settings
as they were. On the command line, `parchies-combat update` does the same; `upload`, `backfill` and `watch` just
mention a new version.

The new exe only ever comes from this project's GitHub releases, and Parchies gives its SHA-256 fingerprint
separately: the app checks the download against it and changes nothing if they differ. The version before is
kept beside the app as `ParchiesCombat.previous.exe` (or `parchies-combat.previous.exe`): run it to go back.
An app somewhere it can't write (say Program Files) points you to the download page instead.

### Logs from before you raided with the guild

If your logs go back to raids with another guild, set a date nothing before which is ever sent: in the app, tick
**Don't send anything from before** under **Your logs** and pick the date; on the command line,
`parchies-combat setup --not-before 2026-01-01` (`--not-before none` clears it). Live sending, uploads and
backfills, old rotated-out logs included, all keep to it, and a backfill tells you the earliest date it sent.
Already sent some? **What you've sent** on the DPS page can remove everything you sent from before a date.

### Which logs

In a folder, the logs are the `eqlog_Name_server.txt` files in it and in its `Logs` folder. Copies and backups
(`eqlog_Name_pq.proj - Copy.txt`, `eqlog_Name_pq.proj.old.txt`) are left out. A log file you pick yourself is used
whatever it's called, as long as it starts `eqlog_Name_`.

**Send past raid nights** also reads old logs that a log tool such as PQ Companion has rotated out:
`eqlog_Name_pq.proj.2026-11-29.bak`, `.bak.txt` or zipped `.bak.zip` (read straight from the zip, never
unpacked). Each is sent once and remembered (by name and size, in your settings), so the next backfill skips it;
`parchies-combat backfill . --again` sends them again. When a log was rotated out mid-raid, each file sends only
its own part of that night, so neither replaces the other.

## Building it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
git clone https://github.com/Empirisoft/parchies-combat.git
cd parchies-combat
dotnet test
dotnet publish src/ParchiesCombat.Gui -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o artifacts/win-x64
dotnet publish src/ParchiesCombat -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o artifacts/win-x64
```

The two exes are in `artifacts/win-x64`: those are the commands the release is built with.

The code: `src/ParchiesCombat.Core` reads logs (`LogParser.cs` is the whole list of what is kept) and sends them;
`src/ParchiesCombat.Gui` is the window app; `src/ParchiesCombat` is the command line.

## How the totals are agreed (in progress)

- **Clocks.** Your log's times are in your PC's time zone; the client converts them to UTC. The site then lines
  each raider's log up with the others, using hits they both saw, so a PC clock a few seconds out doesn't matter.
- **Merging.** One raider sees a given hit once at most. So for each second, attacker, target and amount, the agreed
  count is the most times any one raider saw it. Logs fill in each other's gaps without counting anything twice.
- **Spells.** The game doesn't say whose spell landed (`was hit by non-melee`). Your client knows what you cast, so
  your own nukes can be claimed by you, and other raiders' logs confirm them.
- **Confirmation.** Each player's total shows how much of it two or more raiders saw. DoT ticks are only ever seen
  by the caster, so they are marked as self-reported.

## Licence

MIT: see [LICENSE](LICENSE).
