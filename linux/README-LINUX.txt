TS Voice Forge for Linux (tested target: Fedora)
=================================================

What this is
  The same TS Voice Forge program as on Windows, started through Wine by a small
  launcher script. It runs in its own Wine prefix (~/.local/share/tsvoiceforge/wineprefix)
  so it does not touch your other Wine / Proton setups.

1. Install Wine (once)
     sudo dnf install wine
   (Wine's PulseAudio driver comes with it and works with Fedora's PipeWire, so the
    microphone and speakers work. Optional, for nicer fonts: sudo dnf install winetricks)

2. Unpack and start
     tar xzf TSVoiceForge-linux-x86_64.tar.gz
     cd TSVoiceForge-linux
     ./tsvoiceforge.sh
   The first start prepares the Wine prefix and takes about a minute.

3. Optional: add it to your application menu
     ./install.sh

Using it on Linux
  * Your Linux files are on drive Z: inside the program. Your home folder is
    Z:\home\<your name>\ - pick your TS / RA2 game or mod folder there with
    "Load game / mod". A game you run through Wine/Lutris/Bottles is usually in that
    prefix's drive_c folder.
  * Pick your microphone under "In:" and your speakers under "Out:". If the list is empty
    or silent, check that pipewire-pulseaudio is running (it is by default on Fedora).
  * Recordings are saved inside the Wine prefix:
      ~/.local/share/tsvoiceforge/wineprefix/drive_c/users/<you>/Documents/TS Voice Forge/
    Use "Session > Save session" to get everything in one file wherever you like.
  * Everything else (recording, effects, saving into ecache MIX files) works the same as on
    Windows - see "Help" inside the program.

Troubleshooting
  * Nothing happens: run ./tsvoiceforge.sh from a terminal and read the messages.
  * Wrong / missing symbols in buttons: install winetricks, then
      WINEPREFIX=~/.local/share/tsvoiceforge/wineprefix winetricks corefonts
  * Start fresh: delete ~/.local/share/tsvoiceforge/wineprefix (your recordings in it go too -
    save a session first).

AI voice (optional)
-------------------
The '🎭 AI voice' feature talks to VCClient (https://github.com/w-okada/voice-changer/releases).
On Linux use the native Linux VCClient instead of the Windows one:
    ./vcclient-server --port 18888
and open http://127.0.0.1:18888/ in your browser to add voices. TS Voice Forge (under Wine)
connects to it automatically - do NOT use the '▶ Start VCClient' button on Linux, and leave the
token empty in the ⚙ settings of the AI voice panel. VCClient needs glibc 2.39+ (Fedora 40+).
After '✨ Apply to all lines' the AI voice is baked into the recordings and VCClient can be closed.
