# semod: publish Space Engineers mods to the Steam Workshop

`semod` is a command-line tool that uploads a **Space Engineers 1** mod to the Steam Workshop. It talks to the
Steam client you already have open, so it never asks for your password or Steam Guard code.

Before each upload it checks that you are on the right git branch, logged in as the item's owner, with nothing
uncommitted, and that the scripts compile the way the game will compile them. Then it uploads exactly what the
game's own **Publish** button would, writes the change note from your git commits, and tags the commit.

Runs on **Windows** and **Linux** (native Steam client).

## Contents

- [What you need](#what-you-need)
- [Install](#install)
- [Quick start](#quick-start)
- [Commands](#commands)
- [deploy.json](#deployjson)
- [How init finds things](#how-init-finds-things)
- [Common setups](#common-setups)
- [What publish checks](#what-publish-checks)
- [What gets uploaded](#what-gets-uploaded)
- [The script check](#the-script-check)
- [Troubleshooting](#troubleshooting)
- [Building from source](#building-from-source)

## What you need

- **Steam running and logged in** as the account that owns the Workshop item (for `init`, `status`, `publish`).
- **Space Engineers installed** through Steam (for the script check in `check` and `publish`).
- **git**, and the mod in a git repository.

## Install

Download from [Releases](../../releases/latest). Each file is self-contained: nothing else to install.

- **Windows**: `semod-win-x64.exe`. Rename it `semod.exe` and put it in a folder that is on your `PATH`.
  Windows may warn on first run because the file is not signed: *More info → Run anyway*.
- **Linux**: `semod-linux-x64`. Then:
  ```sh
  install -m 755 semod-linux-x64 ~/.local/bin/semod
  ```

Check it works: `semod --version`.

## Quick start

From inside your mod's git repository:

**1. Create the config.**

```sh
semod init          # add --dev to also plan an Unlisted "(Dev)" copy of the mod
```

`init` finds the mod folder and the mod's existing Workshop items, and writes `deploy.json`:

```
Wrote /home/me/repos/My-Mod/deploy.json:
  {
    "source": "Mod",
    "targets": {
      "main": { "workshopId": 1000000001, "steamIdOwner": "76561190000000001", "branch": "main" },
      "dev":  { "workshopId": 1000000002, "steamIdOwner": "76561190000000002", "branch": "dev" }
    }
  }
  - main: item 1000000001 "My Mod" (Public), found in Mods/My Mod
  - dev: item 1000000002 "My Mod (Dev)" (Unlisted), found in your published items (same title)
```

Read the notes: they say where each ID came from. If the mod is not on the Workshop yet, `main` has no
`workshopId` and the first publish creates the item. Commit `deploy.json`.

**2. See where things stand.**

```sh
semod status
```

```
main: "My Mod" https://steamcommunity.com/sharedfiles/filedetails/?id=1000000001
  branch   main
  owner    76561190000000001 (other account: switch Steam to publish)
  item     Public, tags mod, Other, 107.4 MiB, updated 2026-12-14 22:22
  pending  main: 3 commit(s) since the last update
dev: "My Mod (Dev)" https://steamcommunity.com/sharedfiles/filedetails/?id=1000000002
  branch   dev
  owner    76561190000000002 (you: can publish)
  item     Unlisted, tags mod, 107.8 MiB, updated 2026-12-17 21:21
  pending  dev (checked out): 1 commit(s) since the last update
```

**3. Check the scripts.**

```sh
semod check
```

**4. Try a publish without uploading.**

```sh
semod publish --dry-run
```

This picks the target from the branch you are on, runs every check, and prints exactly what would be sent:
files, tags, visibility and the change note.

**5. Publish.**

```sh
semod publish
```

It shows the same summary, asks `Upload to "My Mod (Dev)"? [y/N]`, uploads with a progress line, and tags the
commit (for example `dev/2026-12-18-1030`). Push the tag if you want it on your remote.

## Commands

Run them inside the mod repo, or point at it with `-C <folder>`.

| Command | What it does | Needs Steam | Needs the game |
|---|---|---|---|
| `semod init` | Writes a first `deploy.json` (see [init](#how-init-finds-things)). Uploads nothing. | optional | no |
| `semod status` | Shows each target's item, owner, and the commits each of its branches would publish. | yes | no |
| `semod check [target]` | Compiles the scripts like the game does. | no | yes |
| `semod publish [target]` | Checks, shows, asks, uploads, tags. | yes | yes |

Without a `target`, `publish` and `check` use **the target of the branch you are on** (see
[branch](#deployjson)). Name the target to pick another one.

### publish options

| Option | Effect |
|---|---|
| `-n`, `--dry-run` | Do every check and show the summary; upload nothing. |
| `-m "text"`, `--message` | Put this text above the commit list in the change note. |
| `-y`, `--yes` | Do not ask before uploading. Required when not run from a terminal (scripts, CI). |
| `--any-branch` | Publish even though you are not on one of the target's branches. |
| `--allow-dirty` | Publish even with uncommitted changes in the mod folder. |
| `--skip-script-check` | Publish even if the scripts do not compile, or the game is not installed. |
| `--no-tag` | Do not create the `<target>/<date>` git tag. |

### init options

| Option | Effect |
|---|---|
| `--dev` | If no dev item exists, add a `dev` target that creates an Unlisted "*title* (Dev)" item on first publish. |
| `--source <folder>` | The mod folder, when `init` cannot pick it (a repo holding several mods). |
| `--force` | Replace an existing `deploy.json`. |

### check options

| Option | Effect |
|---|---|
| `-w`, `--warnings` | Also list compiler warnings (errors are always listed). |

### Exit codes

`0` done · `1` error (bad config, Steam not reachable…) · `3` refused by a check · `4` you answered no.

## deploy.json

One file in the repo root. Each **target** is one Workshop item; you can have as many as you like, with any names.

```jsonc
{
  "source": "Mod",                          // the mod folder, relative to the repo (default "Mod")
  "targets": {
    "main": {
      "workshopId": 1000000001,             // the item
      "steamIdOwner": "76561190000000001",  // the account that owns it
      "branch": "main"                      // publish only from this branch
    },
    "dev": {
      "workshopId": 1000000002,
      "steamIdOwner": "76561190000000002",
      "branch": ["dev", "feature/*"],       // several branches, with patterns
      "visibility": "Unlisted"
    },
    "test": {                               // no workshopId: the first publish creates the item
      "branch": "lava-*",
      "title": "My Mod (Test)",
      "visibility": "Private"
    }
  }
}
```

| Field | Meaning | If left out |
|---|---|---|
| `workshopId` | The Workshop item's ID. | A new item is created on the first publish and its ID is written back here. |
| `steamIdOwner` | The account that owns the item. `publish` refuses if Steam is logged in as someone else. | The owner is read from Steam. |
| `branch` | The branch to publish from: a name, a pattern, or a list of them. `*` matches anything (`/` included), `?` one character. | Any branch. |
| `visibility` | `Public`, `FriendsOnly`, `Unlisted` or `Private`. | Unchanged (new items: `Private`). |
| `title` | The item's title. | Unchanged. **Required** for a new item. |
| `description` | Path of a file in the repo whose text becomes the item's description. | Unchanged. |
| `tags` | Workshop categories, e.g. `["Weapon", "Other"]`. `mod` (and `NoScripts` when there is no `.cs`) is always added. | The item's current categories are kept. |
| `source` | This target's mod folder, if it differs from the top-level `source`. | The top-level `source`. |
| `folder` | Name in the game's `Mods` folder, used by other deploy scripts. | Ignored by semod. |

**Which target is "the target of my branch"?** The one whose `branch` matches the branch you are on. An exact name
beats a pattern (on `feature/lava`, a target with `"feature/lava"` wins over one with `"feature/*"`), and a
pattern beats a target with no `branch` at all. If no target or several targets match equally, semod says so and
asks you to name one.

## How init finds things

`semod init` writes `deploy.json` and uploads nothing. It never replaces an existing one without `--force`.

1. **The mod folder**: `Mod/` if it looks like a mod, else the repo itself (if it has `Data/`, `modinfo.sbmi` or
   `metadata.mod`), else the single mod folder below. If there are several, it lists them and asks for `--source`.
2. **Existing Workshop items**, from three places:
   - the mod's `modinfo.sbmi` (the game writes it when it publishes);
   - the game's `Mods` folder: a link to this mod, or a folder with the same name (`My Mod`, `My Mod (Dev)`,
     `my-mod-dev`… all count);
   - with Steam running, your own published items with the same title.
3. **Main or dev**: an item whose title or folder name says "dev" becomes the `dev` target; the other one `main`.
   Extra matches are listed in the notes, not used.
4. **Branches**: `main` (or `master` if that is what the repo has) for main, `dev` for dev.

Nothing found means `main` is a new item: Private, titled after the folder, created by the first publish. The
notes then say so loudly: if the mod *is* on the Workshop under another account or name, put its ID in
`workshopId` before publishing.

## Common setups

**One public item.**

```json
{ "targets": { "main": { "workshopId": 1000000001, "branch": "main" } } }
```

**A public item and an unlisted test copy** (never load both in the same world):

```json
{ "targets": {
    "main": { "workshopId": 1000000001, "branch": "main" },
    "dev":  { "workshopId": 1000000002, "branch": "dev", "visibility": "Unlisted" } } }
```

On `main`, `semod publish` updates the public item; on `dev`, the test copy.

**Feature branches publish to the test copy too:** `"branch": ["dev", "feature/*"]` on the `dev` target.

**Items on two Steam accounts.** Put each item's owner in `steamIdOwner`. `status` shows which ones the current
account can publish; switch accounts in Steam to publish the others.

**A repo holding several mods.** Each mod needs its own `deploy.json`. Run `semod init` inside each mod's folder
(or its own repo, if they are git submodules), or pass `--source <folder>`.

## What publish checks

`publish` stops before uploading anything if one of these fails. Each has an override for when you mean it.

| Check | Fix, or override |
|---|---|
| Steam is logged in as the item's owner. | Switch account in Steam. |
| You are on one of the target's branches. | `git switch <branch>`, or `--any-branch`. |
| The mod folder has no uncommitted changes. | Commit, or `--allow-dirty`. |
| The scripts compile as in game. | Fix them (`semod check` lists the errors), or `--skip-script-check`. |
| The game is installed, so the scripts can be checked. | Set `SE_BIN64`, or `--skip-script-check`. |

It also warns (without stopping) when nothing changed since the item's last update, when git-ignored files would
be uploaded, and when `deploy.json`'s owner differs from the item's real owner.

## What gets uploaded

semod copies the mod folder to a staging folder and uploads that copy, the same way the game does:

- **Left out**: `modinfo.sbmi`; `.git`, `.vs`, `.idea`, `.vscode` folders; files the game refuses to upload
  (`.bin .dll .exe .ps1 .so .bat …`, the game's full list is in `src/SeModPublisher/ModContent.cs`).
- **Added**: `metadata.mod` (`ModVersion` 1.0) if the mod has none.
- **Preview image**: `thumb.png`, else `thumb.jpg`, from the mod folder.
- **Tags**: your `tags` (or, without any, the item's current ones), plus `mod`, plus `NoScripts` when there is
  no `.cs` file.
- **Item metadata**: the same `ModMetadata` text the game sends.
- **Change note**:
  ```
  Commit 7af8933 (dev)

  - Laser waits for missing parts
  - Personal shield and energy kit
  ```
  The commits listed are the ones since that target's last `<target>/…` tag and since the item's last update, so
  nothing published before is repeated. `-m` adds a line on top.

The staging folder is `~/.cache/semod/stage/` (Windows: `%LOCALAPPDATA%\semod\stage\`) and is deleted after a
successful upload.

## The script check

`semod check`, and `publish` before uploading, compile the scripts with the game's own rules, so a mod that would
fail to load in game is caught before upload:

- Each folder in `Data/Scripts` is compiled as its own assembly, as the game does. A `.cs` file directly in
  `Data/Scripts` is an error (the game may then load none of the mod's scripts); `.cs` files outside
  `Data/Scripts` are ignored by the game and only mentioned.
- Same compiler as the game (Roslyn 2.9.0), **C# 6**, no unsafe code, the game's references from its `Bin64`
  folder, and the game's symbols (`STABLE`, `VERSION_211`, `BUILD_19`… taken from your installed version).
- The **Mod API whitelist**: using anything not allowed (for example `System.IO.File`, reflection,
  `Environment.Exit`) is an error, as are `#pragma warning` and `[SuppressMessage]`.

Example:

```
Scripts  2 file(s) in 2 assembly(ies), game 1.211.019 (BRANCH_STABLE STABLE VERSION_211 BUILD_19), C# 6, 392 whitelist keys
         Bad: 2 error(s)
           Data/Scripts/Bad/Bad.cs(9,33): Error: The type or member 'File' is prohibited
           Data/Scripts/Bad/Bad.cs(11,78): Error: Feature 'out variable declaration' is not available in C# 6. Please use language version 7.0 or greater.
         Good: compiles
```

Limits: the whitelist ships with semod (game version 1.210.014; see `lib/whitelist/README.md`), so an API that a
later game update allowed or banned may be judged wrong. Loading a world remains the final test.

## Troubleshooting

| Message | Cause and fix |
|---|---|
| `cannot connect to Steam … start the Steam client and log in` | Steam is not running, or not logged in. |
| `Steam is running but offline` | Put Steam online. |
| `… is owned by 7656…: switch Steam account` | The item belongs to another account. Log in to Steam as that account. |
| `on branch "x"; target main publishes from "main"` | Switch branch, name another target, or use `--any-branch`. |
| `no target publishes from branch "x"` | Name the target (`semod publish dev`), or add the branch to a target's `branch`. |
| `Scripts NOT CHECKED: Space Engineers not found` | The game is not in a Steam library semod knows. Set `SE_BIN64` to its `Bin64` folder. |
| `not interactive: pass --yes` | You ran `publish` from a script; add `-y`. |
| `Steam: accept the Workshop legal agreement` | Open the item's page on Steam and accept it, or nobody else can see the item. |

### Environment variables

| Variable | Use |
|---|---|
| `SE_BIN64` | The game's `Bin64` folder, if semod cannot find the game. |
| `SE_DATA_DIR` | The game's data folder (the one holding `Mods`), for `init`. |
| `SEMOD_WHITELIST` | Use another Mod API whitelist file. |
| `SEMOD_STEAM_VERBOSE=1` | Show the Steam library's own startup messages. |

## Building from source

You only need this to change semod. To use it, download a [release](#install).

### 1. Get the tools

- **.NET 10 SDK**: https://dotnet.microsoft.com/download (check with `dotnet --version`, it must print `10.…`).
- **git**.

Everything else (the Steam libraries, the compiler, the whitelist) is in the repo or comes from NuGet on the
first build.

### 2. Get the code

```sh
git clone https://github.com/Artur-Mi/se-mod-publisher.git
cd se-mod-publisher
```

### 3. Build and test

```sh
dotnet build                 # builds the tool and the tests
dotnet test                  # runs the unit tests
```

The script check tests only really run on a machine with Space Engineers installed; elsewhere they pass without
checking anything.

### 4. Run your build

Without installing, from inside a mod repo:

```sh
dotnet run --project /path/to/se-mod-publisher/src/SeModPublisher -- status
```

Everything after `--` goes to semod (`-- publish --dry-run`, `-- check -w`…).

### 5. Make an executable

One self-contained file, like the release downloads (no .NET needed to run it). From the repo root:

**Windows** (PowerShell or cmd):

```powershell
dotnet publish src/SeModPublisher -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:DebugType=none -o out
```

Result: `out\semod.exe`. Copy it to a folder on your `PATH`.

**Linux**:

```sh
dotnet publish src/SeModPublisher -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:DebugType=none -o out
install -m 755 out/semod ~/.local/bin/semod
```

Or, on Linux, `./install.sh` builds a smaller version that needs the .NET 10 runtime, puts it in
`~/.local/opt/semod` and links `~/.local/bin/semod` to it. Run it again after each change.

### Making a release

1. Set the new version in `src/SeModPublisher/SeModPublisher.csproj`: `<Version>0.3.0</Version>`.
2. Commit and push.
3. Tag and push the tag:
   ```sh
   git tag v0.3.0
   git push origin v0.3.0
   ```

GitHub Actions (`.github/workflows/release.yml`) then runs the tests, builds `semod-win-x64.exe` and
`semod-linux-x64`, and publishes them as release `v0.3.0` with their checksums.

### Where things are

| Path | Contents |
|---|---|
| `src/SeModPublisher` | The tool. `Program.cs` defines the commands; `Publisher.cs` is the publish flow. |
| `tests/SeModPublisher.Tests` | Unit tests. |
| `lib/steamworks` | Steamworks.NET and Valve's `steam_api` libraries, one set per OS (see its README). |
| `lib/whitelist` | The Mod API whitelist used by the script check (see its README to refresh it). |
| `FINDINGS.md` | How the game publishes and compiles mods, and how semod reproduces it. |

Not done yet: `link` (link the mod into the game's `Mods` folder), macOS, mod.io.

## Licence

MIT, see [LICENSE](LICENSE). `lib/` holds third-party files under their own terms: Steamworks.NET (MIT), Valve's
Steamworks SDK redistributables, and the whitelist from CometWorks/skills (MIT).
