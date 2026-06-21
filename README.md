# Sleep Prompt

Schedule Claude Code prompts to run while you're asleep or away — so your 5-hour quota never goes to waste or if you want a task done after you come back (or wake up).
(This is different from a Claude Routine which is repeatable over the week)

Sleep Prompt is an app that fires `claude` CLI prompts automatically: at a set time of day, or the moment your usage quota frees up. It can resume a session, run in a git worktree, register the run in Claude Desktop's sidebar, and put the machine to sleep when done.

> Tested on **Windows 11** with **Firefox** only. Chrome/Edge cookie reading is implemented but unverified.

![Task editor](Assets/demo.png)

## How it works

Each task shells out to the CLI, prompt on stdin:

```
claude [-r <sessionId>] --model <M> [--effort <E>] [--worktree <name>] \
       --output-format json --dangerously-skip-permissions
```

> `--dangerously-skip-permissions` is passed so scheduled runs are non-interactive. Only schedule prompts and directories you trust.

The `sessionKey` cookie is read automatically if available. Otherwise you can manual override in Settings.

![Settings](Assets/settings.png)

Config and run data live next to the exe in `Data/`: `tasks.json`, `settings.json`, `quota.json`, `runs.log`.

## Requirements

- Windows, **.NET 10 SDK** (`net10.0-windows`)
- **Claude CLI** on `PATH` (or set the path in Settings)
- **WebView2 runtime** (preinstalled on Windows 11)
- You must be already logged in to `claude.ai` for quota reading. (Tested on Firefox only)

## Build & run

```sh
dotnet build
dotnet run
```
