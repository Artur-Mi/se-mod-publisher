# Publishing Space Engineers 1 mods from Linux: findings

Research notes behind semod (2026-12), from publishing a mod's dev Workshop item from Linux with the
game run natively by Pulsar. Game code references are from the decompiled client, `SE_VERSION=1211019`.

## 1. Space Engineers on Linux

- **Pulsar's native Linux build** runs the game on .NET 10 without Proton; the game's working directory is its
  `Bin64`, and a `LinuxCompat` plugin shims Windows paths in the script compiler.
- **Game data folder (native):** `~/.config/SpaceEngineers`, which holds `Mods`, `Saves`, `Storage` and the
  `SpaceEngineers_*.log` files.
- Under Proton the data folder is `<library>/steamapps/compatdata/244850/pfx/drive_c/users/steamuser/AppData/Roaming/SpaceEngineers`.
  Proton prefixes live in the library that holds the game, not always under `~/.local/share/Steam`.
- A Linux symbolic link inside `Mods` works as a local mod (Windows setups use junctions).

## 2. How the game publishes a mod (the reference behaviour)

UI entry: `MyGuiScreenMods` -> tag picker `MyGuiScreenWorkshopTags("mod", MyWorkshop.ModCategories, ...)` ->
`MyWorkshop.PublishModAsync(localModFolder, title, description, workshopIds, tags, visibility)`.

`MyWorkshop.PublishItemBlocking` (Sandbox.Game/Sandbox/Engine/Networking/MyWorkshop.cs):
- One upload per `WorkshopId` (a mod can have a Steam ID and a mod.io ID; `ServiceName` picks the service).
- For an existing item it reads the current item and **keeps its title and visibility** when the caller passes none.
- Reads `<mod>/metadata.mod`, sets `ModVersion` to 1.0 if missing (`CheckAndFixModMetadata`), saves it back.
  Format: XML `<ModMetadata><ModVersion>1.0</ModVersion></ModMetadata>`.
- `CheckModFolder` copies the folder to `<temp>/<pid>-<folder>`, leaving out:
  - `modinfo.sbmi` (ignored path, mods only);
  - every file whose extension is in `m_ignoredExecutableExtensions`: `.action .apk .app .bat .bin .cmd .com
    .command .cpl .csh .dll .exe .gadget .inf1 .ins .inx .ipa .isu .job .jse .ksh .lnk .msc .msi .msp .mst .osx
    .out .pif .paf .prg .ps1 .reg .rgs .run .sct .shb .shs .so .u3p .vb .vbe .vbs .vbscript .workflow .ws .wsf .suo`.
  - Known pitfall: read-only files (e.g. a `.git` folder inside the mod) make the temp cleanup fail and block the
    next publish.
- Preview image: the first of `thumb.png`, `thumb.jpg` found in the mod root.
- Tags: the chosen category tags plus `mod`; if the tags contain `mod` and no `.cs` file exists, adds `NoScripts`
  (`MySteamConstants.TAG_NO_SCRIPTS`).

`MySteamWorkshopItemPublisher` (VRage.Steam/VRage/Steam/MySteamWorkshopItemPublisher.cs), the Steam calls:
- New item: `SteamUGC.CreateItem(appId 244850, k_EWorkshopFileTypeFirst)`.
- Update: `SetItemTitle` (falls back to `Item <id>`), `SetItemTags`, `SetItemVisibility`, `SetItemDescription`
  (only if not blank), `SetItemContent(folder)`, `SetItemPreview(thumbnail)`,
  `SetItemMetadata(MyModMetadataLoader.Serialize(metadata))` (XML of `ModMetadataFile`), then submit with the
  change note.

So a correct publisher must reproduce: content folder filtering, preview, title, tags (+`mod`, +`NoScripts`),
visibility, description, change note and the **metadata string**.

## 3. Ways to upload

### SEWorkshopTool (current Windows path)
- https://github.com/Gwindalmir/SEWorkshopTool, extracted into the game's `Bin64`; needs the Steam client running.
- `SEWorkshopTool push --mods <folder> --message <file> [--visibility V] [--tags ...] [--dry-run]`.
- Uses the game's own assemblies, so it **compiles the scripts against the Mod API first** and sets everything
  the game sets. .NET Framework / Windows only: not usable with the native Linux game.

### SteamCMD `workshop_build_item` (prototyped in a PowerShell script, dropped)
- VDF: `appid`, `publishedfileid`, `contentfolder` (absolute), `previewfile`, `visibility` (0 public,
  1 friends, 2 private, 3 unlisted), `changenote`; `title`/`description` optional.
- Command: `steamcmd +login <account> +workshop_build_item <vdf> +quit`. First login is interactive
  (password + Steam Guard), then cached. Steam client not needed.
- **Cannot set tags or the item metadata**, so only safe for **updating** an item first published by the game
  or SEWT (those values stay as they were). Creating new items this way would leave them without `mod` tags
  and metadata.
- **No script compile check**: must load a world first.
- The publisher has to do the extension filtering itself (drop the same list as the game).
- Exit code and output are the only signals; the script fails on a non-zero code or `ERROR`/`FAILED`/
  `Login Failure` in the output.
- Install without root: `steamcmd_linux.tar.gz` from Valve into `~/.local/opt/steamcmd`, link
  `~/.local/bin/steamcmd`. Needs 32-bit libs (`lib32-gcc-libs`; present when Steam is installed).

### In game, through Pulsar on Linux
- The native game talks to Steam (Workshop mods download), so the Mods screen's **Publish** should work and
  sets everything, including the compile check (untested). Needs the game running and the mod folder (with the
  right `modinfo.sbmi`) in `Mods`; for a second item (dev) that means a second folder or link in `Mods`.

### Direct Steamworks (for a proper tool)
- Call `ISteamUGC` directly (`CreateItem`, `StartItemUpdate`, `SetItem*`, `SubmitItemUpdate`) through a binding
  over `libsteam_api.so`: Steamworks.NET or Facepunch.Steamworks (C#), or a Python binding. Needs the Steam
  client running and logged in as the item owner, and `steam_appid.txt` = `244850` next to the process.
- This is the only route besides the game/SEWT that can set **tags and metadata** and create new items on Linux.

## 4. Compile checking without the game (done: `ScriptCheck.cs`)

- The game (`MyScriptManager.LoadScripts`) compiles every first-level folder of `Data/Scripts` as its own
  assembly; if the first `.cs` it finds sits directly in `Data/Scripts` it logs "misplaced .cs files" and loads no
  scripts of that mod.
- `MyScriptCompiler`: Roslyn **2.9.0** (shipped in `Bin64`), `LanguageVersion.CSharp6`, `DocumentationMode.None`,
  Release, `Platform.X64`, `allowUnsafe: false`. Symbols from `MySpaceGameDefaultIlCompiler`: `BRANCH_<branch>`
  (`BRANCH_STABLE` on the public branch), `STABLE`, `VERSION_<minor>`, `BUILD_<build>` of `SE_VERSION`
  (1211019 → 1.211.019). References: 13 game DLLs from `Bin64` + `VRage.Scripting`, `netstandard`, mscorlib,
  System, System.Core, System.Xml, and the System.Runtime / System.Collections facades.
- Whitelist: `WhitelistDiagnosticAnalyzer` checks IdentifierName/GenericName/QualifiedName symbols not defined in
  source against `MyScriptWhitelist` keys (`TypeKeyExtensions`: `CSharpErrorMessageFormat` display + `, assembly`;
  `ns.*`, `Type+*`, `Type`, `Member(params)`), walking overridden members. `#pragma warning` is prohibited;
  finalizers only for in-game scripts. `MyBlacklistSyntaxVisitor` rejects `SuppressMessageAttribute` first.
- Keys use .NET Framework assembly names, so the checker compiles against the net48 reference assemblies. The
  whitelist itself is registered by game code at startup; the shipped dump comes from CometWorks/skills
  (`tools/whitelist-dump`, a Pulsar plugin reading `MyScriptCompiler.Static.Whitelist`).

## 5. Ideas for the proper tool

- One CLI for many mods (typically each with a `-dev` twin),
  driven by a per-repo `deploy.json` (targets with folder, Workshop ID, owner, branch,
  visibility, tags).
- Steps: git checks -> stage (filter like the game, write the target's `modinfo.sbmi`) -> compile check ->
  change note from git -> upload (Steamworks direct, SteamCMD fallback) -> record new IDs -> tag the commit.
- Works on Windows and Linux; no dependency on PowerShell.
- Handle the dev/main twin pattern: same source, different Workshop item, owner and visibility, never both
  loaded in one world.
- Optional: BBCode description and "other mods" footer management, mod.io as a second service.

## 6. M1 spike results (2026-12-17, `spike/`)

- Credential-free Workshop access works: a .NET 10 process with `SteamAppId=244850` + `steam_appid.txt`, calling
  `SteamAPI.InitEx` against the running native Steam client, gets the logged-in SteamID and queries item details
  (owner, visibility, tags, metadata) with `CreateQueryUGCDetailsRequest`. No login prompt.
- Native lib: NuGet `Facepunch.Steamworks` 2.3.3 is Windows-only. NuGet `Steamworks.NET` 2024.8.0 has managed
  Linux builds but no `libsteam_api.so`, and expects `STEAMUGC_INTERFACE_VERSION020`. Pulsar ships a matched pair
  (`Libraries/Interim/Steamworks.NET.dll` in its install, net8.0, UGC v021 + `libsteam_api.so`); the spike borrows it.
  The real tool needs its own pair (Steamworks.NET GitHub release + SDK redistributable).
- A main item and its dev twin can be owned by different Steam accounts. Publishing needs Steam logged in as the item's owner, so the tool must check the owner and say which account to switch to.
- Metadata Steam returns is the game's serializer output: UTF-16 XML declaration, xsd/xsi namespaces,
  `<ModVersion>1.0</ModVersion>`. Items published by the game carry `mod` plus the chosen category tags.
- Follow-up: the first real content upload (`publish` prototype) to a dev item
  worked: size and update time changed, note recorded, item loaded fine in game. Note-only submits return OK
  but Steam records nothing.

## 7. The tool (`src/SeModPublisher`, 2026-12-17)

- Steamworks pair now vendored from the Steamworks.NET 2025.165.0 standalone release (`lib/steamworks`), managed
  DLL differs per platform (net48 builds, load fine on .NET 10); the project file picks one per RID/OS.
- On Linux, `Environment.SetEnvironmentVariable` does not reach native `getenv`, so `SteamAppId` must be set with
  libc `setenv` (the spike only worked because of `steam_appid.txt` in its folder). No file is written.
- `libsteam_api` prints `[S_API] …`/breakpad lines to fd 1/2 on init; the tool points them at /dev/null during
  init (`SEMOD_STEAM_VERBOSE=1` to see them).
- Commits for the change note are bounded by the item's `m_rtimeUpdated` too, since publishes by other tools
  leave no git tag.
