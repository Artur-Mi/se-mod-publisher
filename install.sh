#!/bin/sh
# Builds semod and installs it for the current user:
#   files in ~/.local/opt/semod, command linked as ~/.local/bin/semod.
# Needs the .NET 10 SDK to build and the .NET 10 runtime to run.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
dest="${SEMOD_INSTALL_DIR:-$HOME/.local/opt/semod}"
bin="${SEMOD_BIN_DIR:-$HOME/.local/bin}"

dotnet publish "$here/src/SeModPublisher" -c Release -r linux-x64 --self-contained false -o "$dest.new" -v quiet
rm -rf "$dest"
mv "$dest.new" "$dest"
mkdir -p "$bin"
ln -sf "$dest/semod" "$bin/semod"
echo "Installed: $bin/semod -> $dest/semod"
case ":$PATH:" in *":$bin:"*) ;; *) echo "Note: $bin is not on PATH" ;; esac
