#!/usr/bin/env bash
# TS Voice Forge launcher for Linux (Fedora etc.): runs the Windows build through Wine
# in its own Wine prefix, so it never touches your other Wine programs.
set -u
HERE="$(cd "$(dirname "$(readlink -f "$0")")" && pwd)"
EXE="$HERE/TSVoiceForge.exe"
export WINEPREFIX="${TSVF_WINEPREFIX:-$HOME/.local/share/tsvoiceforge/wineprefix}"
export WINEARCH=win64
export WINEDEBUG="${WINEDEBUG:--all}"

say() {
  echo "$1" >&2
  if command -v zenity >/dev/null 2>&1; then zenity --error --title="TS Voice Forge" --text="$1" 2>/dev/null
  elif command -v kdialog >/dev/null 2>&1; then kdialog --title "TS Voice Forge" --error "$1" 2>/dev/null
  elif command -v notify-send >/dev/null 2>&1; then notify-send "TS Voice Forge" "$1"; fi
}

if ! command -v wine >/dev/null 2>&1; then
  say "Wine is not installed.

Fedora:   sudo dnf install wine
Ubuntu:   sudo apt install wine64
Arch:     sudo pacman -S wine

Then start TS Voice Forge again."
  exit 1
fi

if [ ! -d "$WINEPREFIX/drive_c" ]; then
  echo "First start: preparing a Wine prefix in $WINEPREFIX (takes a minute)..." >&2
  mkdir -p "$WINEPREFIX"
  wineboot --init >/dev/null 2>&1
  # nicer fonts if winetricks is available (optional)
  if command -v winetricks >/dev/null 2>&1; then winetricks -q corefonts >/dev/null 2>&1 || true; fi
fi

cd "$HERE"
exec wine "$EXE" "$@"
