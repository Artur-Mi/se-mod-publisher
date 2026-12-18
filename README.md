# se-mod-publisher

`semod` uploads a Space Engineers 1 mod to the Steam Workshop through the **Steam client that is already
running and logged in**: no password, Steam Guard or SteamCMD login. It prepares the upload the way the game's
own Publish button does (same left-out files, `mod`/`NoScripts` tags, item metadata, `thumb` preview), checks git
and the Steam account first, **compiles the scripts the way the game does** (C# 6, Mod API whitelist), writes the
change note from git, and tags the commit it published.

Works on Linux (native Steam client) and Windows. Background and research: [FINDINGS.md](FINDINGS.md).

## Install

Download from [Releases](../../releases/latest), no .NET needed:

- Windows: `semod-win-x64.exe`; put it in a folder on `PATH` (renamed `semod.exe` if you like).
- Linux: `semod-linux-x64`; `chmod +x`, then put it on `PATH` as `semod`.

From source (.NET 10 SDK): `./install.sh` on Linux (→ `~/.local/bin/semod`), or on Windows
`dotnet publish src/SeModPublisher -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o <folder>`.
Pushing a `v*` tag builds both binaries and publishes the release (`.github/workflows/release.yml`).

## Use

Run inside a mod repo (or pass `-C <repo>`):

```sh
semod init [--dev]           # write a first deploy.json (finds the mod's existing Workshop items)
semod status                 # Steam account, every target's item, what each of its branches would publish
semod check [-w]             # compile the scripts like the game does (no Steam needed; -w lists warnings)
semod publish dev --dry-run  # show exactly what would be sent, upload nothing
semod publish dev            # check, show, ask, upload, tag dev/<yyyy-MM-dd-HHmm>
```

`publish` options: `-m "text"` (above the commit list in the change note), `-y` (no question; needed when not
in a terminal), `--allow-dirty`, `--any-branch`, `--no-tag`, `--skip-script-check`.

Publishing is refused when: Steam is logged in as another account than the item's owner, the repo is on another
branch than the target's, the mod folder has uncommitted changes, or the scripts do not compile in game (or cannot
be checked because the game is not installed). Exit codes: 0 ok, 1 error, 3 refused, 4
cancelled.

## Starting in a new repo: `semod init`

`init` writes `deploy.json` for the mod in the current folder and uploads nothing. It finds:

- the mod folder: `Mod/`, else the repo itself if it has `Data/`, `modinfo.sbmi` or `metadata.mod`, else the one
  mod folder below (several: pass `--source <folder>`, or run it in each mod's own repo);
- the mod's Workshop items: in the repo's `modinfo.sbmi`, in the game's `Mods` folder (a link to this mod, or a
  folder with the same name, `-dev` / `(Dev)` twins included) and, with Steam running, among your published items
  with the same title. Items named "dev" become the `dev` target, the other one `main`;
- branches: `main` (or `master`) for main, `dev` for dev.

With no existing item, `main` is a new Private item created by the first publish; `--dev` adds a new Unlisted
"<title> (Dev)" item when no dev item was found. It never replaces a `deploy.json` without `--force`. Check what it
wrote (the notes say where each ID came from) and commit it.

## Config: `deploy.json` in the repo

```jsonc
{
  "source": "Mod",                       // mod folder in the repo (default Mod); a target may override it
  "targets": {
    "main": { "workshopId": 1000000001, "steamIdOwner": "76561190000000001", "branch": "main" },
    "dev":  { "workshopId": 1000000002, "steamIdOwner": "76561190000000002", "branch": "dev",
              "visibility": "Unlisted" },
    "test": { "branch": ["feature/*", "lava-*"], "title": "My Mod (Test)", "visibility": "Private" }
  }
}
```

Targets are free-form: any number, any names, each one Workshop item. Each keeps its own `<target>/<date>` tags,
so its change notes list only what that target has not published yet. `status` lists, per target, every local
branch it may publish from and the commits on it since the item's last update (read with `git log`, nothing is
checked out).

Per target, all optional except as noted:

- `workshopId`: the item. Leave it out (or `""`) to **create** a new item on publish; the new ID is written back.
- `steamIdOwner`: the account that owns the item (checked against Steam).
- `branch`: the branch it publishes from, a pattern (`*` any characters, `/` included; `?` one character), or a
  list of them, e.g. `["dev", "feature/*"]`. Left out: any branch.
- `visibility`: `Public`, `FriendsOnly`, `Private`, `Unlisted`; left out keeps the item's (new items: `Private`).
- `tags`: Workshop category tags such as `["Other"]`; `mod`, and `NoScripts` when there is no `.cs`, are added.
- `title`: sets the title (required for a new item); left out keeps the item's.
- `description`: a file in the repo whose text becomes the description; left out keeps the item's.
- `folder`: the name in the game's `Mods` folder, used by deploy scripts; ignored here.

## What is sent

- Content: a copy of the mod folder in `~/.cache/semod/stage/<id>` (removed after a successful
  upload) without `modinfo.sbmi`, `.git`/`.vs`/`.idea`/`.vscode` folders and the game's blocked extensions
  (`.bin .dll .exe .ps1 .so …`, see `ModContent.cs`). `metadata.mod` is added when missing.
- Metadata: the game's `ModMetadata` XML with `ModVersion` from `metadata.mod` (default 1.0).
- Change note: `Commit <hash> (<branch>)`, then the commit subjects since the last `<target>/…` tag and after
  the item's last update.

## Script check

`check`, and `publish` before uploading, compile the scripts as the game does when a world loads
(`MyScriptManager` / `MyScriptCompiler`, Mod API target):

- one assembly per folder in `Data/Scripts` (scripts directly in `Data/Scripts` are an error; `.cs` files
  elsewhere are not compiled by the game and only noted);
- Roslyn 2.9.0 (the game's version), C# 6, Release, x64, no unsafe code, the game's symbols (`BRANCH_STABLE`,
  `STABLE`, `VERSION_<minor>`, `BUILD_<build>` from the installed game);
- references: the game's assemblies from `Bin64` plus .NET Framework 4.8 reference assemblies (shipped);
- the Mod API whitelist (prohibited types/members, `#pragma warning`) and the attribute blacklist
  (`SuppressMessage`).

The game is found through Steam's library folders; set `SE_BIN64` to its `Bin64` otherwise. The whitelist ships
in `lib/whitelist` (see its README; `SEMOD_WHITELIST` points at another file). Not reproduced: the game's
ProtoMember / performance counter rewriting, which does not change whether a mod compiles. Load a world for the
final word.

## Not done yet

- Creating a new item is implemented but untested.
- `link` (link the mod into the game's `Mods`).
- macOS; mod.io.

## Layout

- `src/SeModPublisher`: the tool. `lib/steamworks`: Steamworks.NET 2025.165.0 + Valve's `steam_api`
  redistributables, per platform (see its README). `lib/whitelist`: the Mod API whitelist.
  `tests/`: unit tests (`dotnet test`; the script check tests run only where the game is installed).

## Licence

MIT, see [LICENSE](LICENSE). `lib/` holds third-party files under their own terms (Steamworks.NET: MIT;
`steam_api`: Valve's Steamworks SDK redistributables; the whitelist: MIT, CometWorks/skills).
