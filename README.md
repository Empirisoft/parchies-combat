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
- deaths, zone changes, and a pet naming its owner (`Konab says 'My leader is Kayly.'`)

It **never** reads or sends chat: tells, says, guild, group, raid, shouts, channels. Every chat line has a quote mark
in it, and any line with a quote mark is dropped before anything else is checked. The one exception is a pet's
"My leader is ...", which is matched whole. It sends **parsed facts**, never your log lines. The tests in
`tests/` check that chat lines are left out.

Don't take our word for it:

- **Read the code.** It's short. `LogParser.cs` is the whole list of what is kept.
- **Build it yourself** (below) instead of downloading anything.
- **Run `preview` first.** It writes exactly what would be sent to a file and sends nothing.

## Getting started

1. Log in to Parchies with Discord and claim your main on **My Pig**.
2. On the **DPS** page, get your upload key. It's shown once; keep it like a password. Getting a new one turns the
   old one off.
3. Turn logging on in EverQuest: `/log on`.
4. Get the client: download `parchies-combat.exe` from the
   [latest release](https://github.com/Empirisoft/parchies-combat/releases/latest) (64-bit Windows; nothing else
   to install) and put it somewhere handy, such as your EverQuest folder. Or build it yourself (below).

   Windows may say it "protected your PC", because the exe isn't signed: choose **More info**, then **Run anyway**.
   To check your download is the published one, compare `Get-FileHash parchies-combat.exe` (in PowerShell) with
   the SHA-256 on the release page.

5. Open a command prompt in the folder with the exe, and save your key:

   ```
   parchies-combat setup <your key>
   ```

6. Before a raid, start it watching your log (Ctrl+C to stop):

   ```
   parchies-combat watch .
   ```

   Or send a raid afterwards:

   ```
   parchies-combat preview . --since 4h     (look first, if you like)
   parchies-combat upload  . --since 4h
   ```

   The `.` means "this folder" (your EverQuest folder, if the exe is there): the log played most recently is used.
   From anywhere else, give the folder instead, e.g. `"C:\EverQuest"`.

Run `parchies-combat help` for every option. Logs are only accepted from **your own characters** (your claimed
main and its alts on Parchies). Sending the same time span again replaces what you sent before, so nothing is ever
counted twice.

## Building it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
git clone https://github.com/Empirisoft/parchies-combat.git
cd parchies-combat
dotnet test
dotnet publish src/ParchiesCombat -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o artifacts/win-x64
```

The exe is in `artifacts/win-x64`. That is the command the release exe is built with. Or skip the exe and run it
straight from the source: `dotnet run --project src/ParchiesCombat -- <command>`.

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
