# Mod API whitelist

`ModApiWhitelist.txt` is the Space Engineers Mod API whitelist dumped from game version **1.210.014**, taken
unchanged from https://github.com/CometWorks/skills (`skills/se-dev-mod/ModApiWhitelist.txt`, commit 5f293662d3 (2026-01-18)),
MIT licensed (`LICENSE-CometWorks-skills.txt`).

One key per line in the game's own form (`MyScriptWhitelist`): `Namespace.*, Assembly`, `Type+*, Assembly`
(type and all members), `Type, Assembly` (type only) or `Type.Member(params), Assembly`. To refresh it after a
game update, dump it again with that repository's `tools/whitelist-dump` on Windows, or point
`SEMOD_WHITELIST` at another file.
