# Upload format, version 1

What the client sends to Parchies. Anyone can write their own client from this.

## Request

```
POST /api/combat/uploads
Authorization: Bearer <upload key>
X-Parchies-Client: parchies-combat/0.1.0
Content-Type: application/json
Content-Encoding: gzip        (optional, recommended)
```

```json
{
  "format": 1,
  "client": "parchies-combat/0.1.0",
  "logger": "Hogfather",
  "server": "pq.proj",
  "from": 1733700000,
  "to": 1733703600,
  "events": [
    { "t": 1733700012, "k": "melee", "a": "Bob", "v": "slashes", "d": "a gnoll", "n": 25 },
    { "t": 1733700013, "k": "nonmelee", "d": "a gnoll", "n": 120 },
    { "t": 1733700013, "k": "slain", "a": "Bob", "d": "a gnoll" }
  ]
}
```

- `logger` is the character whose log it is: `Name` in `eqlog_Name_server.txt`. It must be one of the uploader's
  own characters on Parchies (their claimed main or its alts), or the upload is refused.
- `from` (included) and `to` (not included) are the span of time the upload covers, in Unix seconds UTC. Every
  event's `t` is inside it. An upload **replaces** anything the same logger sent before for the same span, so
  sending a raid again never counts it twice. An upload of more than 40,000 events is split into several uploads
  with spans that don't overlap; a second is never split between two.
- `t` is when the line was written, in Unix seconds UTC. The client converts from the PC's own time zone.
- "You" in a log line becomes the logger's name.

Answers are JSON. Success is `200 { "id": "...", "accepted": 1234, "message": "..." }`. Failure is an HTTP error
with `{ "message": "..." }` (401: unknown or revoked key; 403: not your character; 400: bad upload).

Limits: 40,000 events per upload; names, spells and zones up to 64 characters; times from 2020 on, and no more
than 10 minutes ahead of the server's clock. Old raids are welcome: the merge sets aside a log that disagrees with
the rest.

## Raid nights

```
GET /api/combat/raid-nights
```

Every raid night the site knows of, oldest first, for backfilling: OpenDKP's raids (one per US Eastern date) and
Parchies' own. No key needed.

```json
[ { "date": "2024-11-02", "name": "Sky plus dragons", "from": 1730577600, "to": 1730617200 } ]
```

`from` and `to` are the night's window in Unix seconds UTC: 4 pm to 3 am Eastern by default, widened to cover a
Parchies raid's ticks. A backfill sends one upload per night per log, spanning exactly that window, with only the
events inside it.

## Client release

```
GET /api/combat/client-release
```

The release the apps should be on, for their update check. No key needed; 404 when none is set.

```json
{
  "version": "0.6.0",
  "notes": "The app now updates itself.",
  "gui": { "url": "https://github.com/Empirisoft/parchies-combat/releases/download/v0.6.0/ParchiesCombat.exe", "sha256": "…" },
  "cli": { "url": "https://github.com/Empirisoft/parchies-combat/releases/download/v0.6.0/parchies-combat.exe", "sha256": "…" },
  "rollback": false
}
```

An app moves to `version` when it's newer than its own, or, with `rollback`, whenever it differs. It downloads
only from `https://github.com/Empirisoft/parchies-combat/releases/download/` and refuses a download whose SHA-256
isn't `sha256`.

## Location

```
POST /api/combat/location
Authorization: Bearer <upload key>
X-Parchies-Client: parchies-combat/0.7.0
Content-Type: application/json
```

```json
{ "client": "parchies-combat/0.7.0", "logger": "Hogfather", "zone": "Vex Thal", "entered": 1733700000, "seen": 1733703600 }
```

Where a character is, sent while sending live unless "share my zone" is off: when they zone, when sending starts
(the zone found by reading back through the log), and every 60 seconds while their log has had a line in the last
30 minutes. `zone` is as in a `zone` event; `entered` is when they entered it and `seen` the time of the log's last
line, both Unix seconds UTC. `logger` must be one of the key owner's characters, as for uploads.

Success is `200`. Failure is as for uploads (401, 403, 400). A site that answers 404 doesn't take locations; the
client stops sending them until it's restarted.

## Raid state

```
POST /api/combat/raid-state
Authorization: Bearer <upload key>
X-Parchies-Client: parchies-combat/0.9.0
Content-Type: application/json
```

```json
{ "client": "parchies-combat/0.9.0", "logger": "Hogfather",
  "members": [ { "name": "Hogfather", "level": 65, "class": "Cleric", "group": 1, "rank": "Raid Leader" },
               { "name": "Bob", "level": 60, "class": "Rogue", "group": 0 } ] }
```

`group` is the raid window's group (1 to 12, 0 for ungrouped) and `rank` is "Raid Leader" or "Group Leader"; apps
before 0.9.0 send neither.

The raid the sender is in, from Zeal's pipe, sent while sending live: once it has changed and held still for a few
seconds, and every 60 seconds otherwise. The site keeps tonight's roster by it and takes a raid tick on the hour
and half hour. `logger` must be one of the key owner's characters and must be in `members` (1 to 72 of them).

Success is `200 { "recording": true, "message": "..." }`; `recording` is false when no raid is on or the list is
too small to count. Failure is as for uploads (401, 403, 400). A site that answers 404 doesn't take raid lists.

## Events

| `k` | Fields | From the log line |
|---|---|---|
| `melee` | `a` `v` `d` `n` | `Bob slashes a gnoll for 25 points of damage.` / `You crush a gnoll for 2 points of damage.` (as the logger, verb in the third person) / `A gnoll hits YOU for 7 points of damage.` (target is the logger) |
| `nonmelee` | `a` `d` `n` | `Eern hit a gnoll for 1750 points of non-melee damage.` (spells, procs, damage shields: the game names whose to everyone else) / `a gnoll was hit by non-melee for 120 points of damage.` / `You were hit by non-melee for 12 damage.` (no `a`: the game doesn't say whose, and that's how your own spells appear in your log) |
| `dot` | `a` `d` `n` `s` | `a gnoll has taken 24 damage from your Choke.` (`a` is the logger) |
| `slain` | `a` `d` | `a gnoll has been slain by Bob!` / `You have slain a gnoll!` / `You have been slain by a gnoll!` |
| `died` | `d` | `a gnoll died.` / `You died.` |
| `cast` | `a` `s` | `You begin casting Choke.` |
| `interrupted` | `a` | `Your spell is interrupted.` |
| `fizzle` | `a` | `Your spell fizzles!` |
| `resist` | `a` `s` | `Your target resisted the Choke spell.` |
| `zone` | `a` `o` | `You have entered West Freeport.` / `You have entered Nagafen's Lair.` (not "an area where…" or "an Arena (PvP) area"; left out with "share my zone" off) |
| `pet` | `a` `o` | `Konab says 'My leader is Kayly.'` (`a` the pet, `o` the owner) |

Melee verbs: hits, slashes, crushes, pierces, punches, kicks, bashes, backstabs, bites, claws, gores, mauls, stings,
smashes, slams, strikes, rends, slices, shoots, frenzies on.

No other line is ever used. A line with a quote mark (`'` or `"`) is always dropped, except the pet line and the
zone line above, which must match whole (a zone name has only letters, digits, spaces, apostrophes, commas, backticks, hyphens and brackets).

## Known limits

- An `/emote` can be written to look like a melee line, and everyone nearby sees it, so it would be corroborated.
  The site has to check that hits are believable (per verb and level), not just confirmed.
- Your own spells appear in your log as `nonmelee` with no caster; everyone else's log names you. The site pairs
  them by time, target and amount. (Clients before 0.3.0 sent no named non-melee at all.)

## Hit points and target (from 0.10.0, with Zeal)

Both need Zeal; hit points also need `/pipeverbose on` in game. Same key and `logger` rules as uploads.

```
POST /api/combat/hp
{ "client": "...", "logger": "Hogfather", "members": [ { "name": "Bob", "hp": 640 } ] }
```

`hp` is the raider's hit points in thousandths of their maximum. Sent the moment any value changes, and all of them
every 3 seconds. Many clients see the same hit: the site keeps the lowest value among the clients heard from in the
last 8 seconds and pulses a raider once when that falls, so reports are never added up. Answer: 204.

```
POST /api/combat/target
{ "client": "...", "logger": "Hogfather", "name": "Lord_Nagafen", "level": 55, "class": 1, "race": 49, "zone": 32, "spawnId": 1234 }
```

The NPC the character has targeted, once it has been held for 0.4 seconds and every 8 seconds while kept; an empty
`name` clears it. Players and corpses are never sent. The site looks the mob up on PQDI. Nothing else from Zeal's
player message (position, pet and so on) is read.
