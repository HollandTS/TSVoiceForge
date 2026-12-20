#!/usr/bin/env bash
# Adds TS Voice Forge to your application menu (no root needed). Run once from the unpacked folder.
set -e
HERE="$(cd "$(dirname "$(readlink -f "$0")")" && pwd)"
chmod +x "$HERE/tsvoiceforge.sh"
mkdir -p "$HOME/.local/share/applications" "$HOME/.local/share/icons/hicolor/256x256/apps"
cp "$HERE/tsvoiceforge.png" "$HOME/.local/share/icons/hicolor/256x256/apps/tsvoiceforge.png"
cat > "$HOME/.local/share/applications/tsvoiceforge.desktop" <<DESK
[Desktop Entry]
Type=Application
Name=TS Voice Forge
Comment=Record Tiberian Sun / Red Alert 2 infantry voices
Exec="$HERE/tsvoiceforge.sh"
Path=$HERE
Icon=tsvoiceforge
Terminal=false
Categories=AudioVideo;Audio;Game;
StartupWMClass=tsvoiceforge.exe
DESK
update-desktop-database "$HOME/.local/share/applications" >/dev/null 2>&1 || true
echo "Done - 'TS Voice Forge' is now in your application menu."
echo "(If Wine is missing: sudo dnf install wine)"
