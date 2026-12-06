# KvStore: a persistent, append-only key-value store

A small Redis-style key-value database written in C# (.NET 11) for the
*Build Your Own Database* project.

- Student: tevybub (EUID: tld0203). Built with AI assistance; see the [AI usage statement](#ai-usage-statement) at the end.
- Reads commands from STDIN, one per line, and writes replies to STDOUT.
- Every write is appended to `data.db` and flushed to disk before the reply is printed.
- On startup the log is replayed to rebuild the in-memory index.
- The index is a hand-written sorted array with binary search (`SortedIndex<T>`).
  It does not use `Dictionary` or any other built-in map.

## Build and run

```sh
dotnet build -c Release
# Windows
src\KvStore\bin\Release\net11.0\kvstore.exe
# Linux / macOS
./src/KvStore/bin/Release/net11.0/kvstore
```

`data.db` is created in the **current working directory**.

## Commands

| Command | Reply |
|---|---|
| `SET <key> <value>` | `OK` |
| `GET <key>` | the value, or an empty line if missing |
| `DEL <key> [key ...]` | number of keys removed |
| `EXISTS <key> [key ...]` | number of keys that exist |
| `MSET <k1> <v1> [k2 v2 ...]` | `OK` (written atomically) |
| `MGET <k1> [k2 ...]` | one line per key: the value or `(nil)` |
| `EXPIRE <key> <seconds>` | `1` if the TTL was set, `0` if the key is missing |
| `TTL <key>` | seconds left, `-1` if there is no TTL, `-2` if missing |
| `RANGE <start> <end>` | keys in `[start, end]`, one per line, then `END`. `""` = unbounded |
| `BEGIN` / `COMMIT` / `ABORT` | `OK` |
| `HSET <hash> <field> <value> [field value ...]` | number of new fields |
| `HGET <hash> <field>` | the value, or an empty line |
| `HGETALL <hash>` | field and value on alternate lines, then `END` |
| `LPUSH` / `RPUSH <key> <value> [value ...]` | new list length |
| `LPOP` / `RPOP <key>` | the removed element, or an empty line |
| `LRANGE <key> <start> <stop>` | elements one per line, then `END` (negative indexes count from the end) |
| `INCR` / `DECR <key>` | the new value |
| `FLUSHDB` | `OK` |
| `EXIT` | closes the program |

Arguments are separated by spaces. Use double quotes for text that contains
spaces (`SET greeting "hello world"`), and `""` for an empty string.
Errors print one line starting with `ERR` (or `WRONGTYPE` when a command is used
on the wrong kind of value).

## Design

```
src/KvStore/
  Program.cs               STDIN/STDOUT loop
  Cli/Tokenizer.cs         splits a line into arguments (handles quotes)
  Cli/CommandProcessor.cs  validates arguments, dispatches, formats replies
  Storage/SortedIndex.cs   the in-memory index (sorted arrays + binary search)
  Storage/Entry.cs         a stored value: string, hash or list, plus its expiry
  Storage/AppendLog.cs     the append-only data.db file
  Storage/Database.cs      command semantics, persistence and transactions
tests/KvStore.Tests/       xUnit tests for every layer
```

**Log format.** Each mutation is a single line of tab-separated fields, for
example `SET<TAB>key<TAB>value`. Tabs, newlines and backslashes inside values
are escaped. The record types are `SET`, `UPD` (INCR/DECR, which keeps the TTL),
`DEL`, `EXPIREAT` (an absolute Unix-ms time), `HSET`, `LPUSH`, `RPUSH`, `LPOP`,
`RPOP` and `FLUSH`.

**Durability.** Each record is written first and flushed with `fsync`, and only
then applied to memory (write-ahead). Startup replays the same records through
the same `Apply` method, so the state after a restart always matches what was
acknowledged. Later records win over earlier ones: last write wins.

**Atomicity and crash recovery.** A multi-record write (MSET or a COMMIT) is
framed by `#BATCH` ... `#END` lines. On replay, a batch with no `#END`, or a final
line with no newline (a torn write), is discarded.

**Expiration.** Expiry is stored as an absolute time and checked lazily
whenever a key is read. Because the time is absolute, replaying the log reaches
the same decision about which keys have expired.

**Transactions.** `BEGIN` snapshots the index. Writes apply to memory right away,
so reads inside the transaction see them, but their log records are held back.
`COMMIT` writes them as one atomic batch. `ABORT` restores the snapshot.
A transaction that is never committed is never written to disk.

## Design ideas, explained

1. **The log is the source of truth, memory is a cache.** Instead of rewriting
   the whole database on each change, every change is added as one new line at
   the end of `data.db`. Appending is fast and safe: an existing line is never
   overwritten, so a crash can damage at most the last line. On startup the
   program reads the log from the top and redoes every change, which rebuilds
   the exact same state in memory.
2. **Write to disk before replying.** A command only prints `OK` after its log
   line has been flushed to the disk (`fsync`). If the program is killed right
   after, the change is still there. This idea is called *write-ahead logging*.
3. **One code path for live writes and replay.** Live commands and startup
   replay both go through the same `Apply` method. Because they can't drift
   apart, "what I saw before the restart" equals "what I see after".
4. **Last write wins.** Replay goes in order, so a later `SET` for a key simply
   replaces the earlier one.
5. **Your own index instead of `Dictionary`.** The simplest option is a list of
   pairs scanned one by one (O(n) per lookup). This project keeps the keys in a
   *sorted* array and uses binary search (O(log n) lookups). Sorting also makes
   `RANGE` easy: the matching keys sit next to each other.
6. **Store absolute expiry times.** `EXPIRE k 10` saves "expires at
   12:00:10" rather than "10 seconds left". A relative time would be wrong after
   a restart, but an absolute time gives the same answer during replay. Expired
   keys are removed *lazily*, when they're next read, so no background timer is
   needed.
7. **All-or-nothing groups.** `MSET` and `COMMIT` write several lines, wrapped
   in `#BATCH` ... `#END`. If a crash happens partway through, replay sees no
   `#END` and skips the whole group, so you never get half a transaction.
8. **Transactions = snapshot + held-back writes.** `BEGIN` copies the current
   state. Changes apply to memory, so you can read your own writes, but their log
   lines wait in a list. `COMMIT` writes that list to disk; `ABORT` restores the
   copy.
9. **Small layers with one job each.** The tokenizer splits text, the command
   processor checks arguments and formats output, the database holds the rules,
   and the log handles the file. Each layer can be tested on its own.

## Testing and linting

```sh
dotnet test                              # unit tests
dotnet format --verify-no-changes        # lint / formatting
```

Analyzers run on every build with warnings treated as errors (see
`Directory.Build.props` and `.editorconfig`). GitHub Actions
(`.github/workflows/ci.yml`) runs the lint and test jobs on every push.

## Blackbox testing (Gradebot)

```sh
dotnet build -c Release
gradebot project-1 --dir . --run "src/KvStore/bin/Release/net11.0/kvstore.exe"
```
## AI usage statement

I used **Claude Code** (Anthropic's AI coding assistant, model Claude Opus 5.5)
for this assignment. Given the assignment text, it chose the design and wrote
the C# implementation, the unit tests, the GitHub Actions workflow and this
README. It installed Git and the GitHub CLI and read the Gradebot source to learn
the exact output format each test expects. It also ran the unit tests, the
`dotnet format` lint check and a trial Gradebot run. The "Design ideas,
explained" section is its explanation of the design, which I used to learn how
the store works. I chose the language (C#), confirmed the Gradebot version for
my course, and supplied my GitHub username and EUID. I also used **ChatGPT**
separately, asking it for suggestions and explanations so I could understand
the flow of the program.

What we did, step by step:

1. I gave Claude Code the assignment description and asked it to build the
   project, asking me for any information it needed.
2. I chose C# / .NET, let it install Git and the GitHub CLI, and gave it the
   Gradebot release for my course, my EUID and my GitHub username.
3. It read the Gradebot source to learn the expected output, then wrote the
   key-value store, the unit tests, the lint setup and the CI workflow.
4. It ran the unit tests, the lint check and a trial Gradebot run, which passed
   every functional test.
5. I asked how long writing it myself would take and whether ASP.NET could be
   used. It explained that ASP.NET is for web servers and that this assignment
   needs a console app that reads STDIN.
6. I asked it to explain the design in the README, which produced the "Design
   ideas, explained" section.
7. I gave it the course AI policy and it wrote this statement.
