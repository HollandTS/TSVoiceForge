<p align="center"><img src="docs/icon.png" width="128" alt="TS Voice Forge icon"></p>

# TS Voice Forge

Record your own **Tiberian Sun / Firestorm / Red Alert 2 / Yuri's Revenge** infantry voices and
put them straight into your mod.

Load your game or mod folder, and every unit appears with its cameo. Pick one, and all its voice
lines (select, move, attack, die...) are listed, ready to record. Then shape the voice with
effects and save it as `.aud` (TS) or into `audio.bag` (RA2), optionally right into your
`ecache##.mix` with the INIs updated.

![Main window](docs/main.png)

## Download

Get the latest build from **[Releases](../../releases)**:

| File | For |
| --- | --- |
| `TSVoiceForge.exe` | Windows 10/11 x64. One file, nothing to install. |
| `TSVoiceForge-linux-x86_64.tar.gz` | Linux (made for Fedora). Runs the Windows build through Wine: `sudo dnf install wine`, unpack, `./tsvoiceforge.sh`. See `README-LINUX.txt` inside. |

## Features

- **Game aware**: reads MIX files (incl. encrypted and nested), rules/art/sound INIs and
  Firestorm overrides, and loads the units with their cameos. Shows which sounds other units
  share, and can give a unit its own voice set.
- **Recording**: pick the input/output device, gain, level meter, countdown, auto-stop on
  silence, an adjustable max take length (auto = 3x the original), and auto-advance to the
  next line. Every raw take is kept.
- **Editing**: waveform with zoom, selection and In/Out flags, crop, delete, silence, fades,
  normalize, per-line volume, rumble removal, de-pop, auto-trim. Undo/redo covers edits,
  flags, volume and effect changes.
- **Noise**: spectral noise reduction from a selection, room tone or auto profile, plus the
  **Denoiser** window. It shows the noise spectrum: drag a threshold line, and everything under it
  is removed. It also has a level-gate line.
- **Voice FX chain** (per unit, with presets): pitch & formant, speed, two radios (classic
  field radio and digital walkie-talkie), robot, vocoder, whisper, harmonizer, metal
  resonator, ring mod, distortion, bit crusher, chorus, flanger, vibrato, echo, reverb,
  compressor, gate, denoiser, EQ and volume.
- **🎭 AI voice**: turns your recording into a completely different voice (RVC voice
  conversion) through the free [VCClient](https://github.com/w-okada/voice-changer) app running
  on the same PC. Pick a voice model, set the pitch, and the rest of the chain (radio, clicks,
  Similar to original) works on the new voice. Runs on CPU or any DirectX 12 GPU.
  Start VCClient with the **▶ Start VCClient** button in the AI voice panel (VCClient started
  on its own locks other programs out).
- **Apply AI voice**: bakes the AI voice into the recordings, so playing and saving no longer
  need VCClient (your own voice is kept and can be put back).
- **Use the game's own voices**: use an original sound as a recording, clone a unit's original
  voices as its own new voice set and put any effect over all of them, copy all voices to
  another unit, or **copy a unit's voices from another mod / game** in one click.
- **Similar to original**: reshapes each line to its original game sound (tone/EQ and radio
  band, compression, loudness; pitch and length optional).
- **Radio click**: a press-to-talk click before and/or after lines (several styles, or copied
  from the original).
- **Saving**: Westwood IMA ADPCM `.aud` (export-only mode also writes the INI lines to paste); RA2 `audio.bag/.idx`; export only, loose files, or
  straight into a MIX (with backups) with the INIs updated.
- **Sessions**: save or load everything (lines, scripts, effects, recordings) as one file.

![Denoiser](docs/denoiser.png)

## Building

Needs the .NET 10 SDK on Windows.

```
cd src
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ../release/windows
```

`TSVoiceForge.exe --selftest <gameDir> <outDir> [some.aud]` runs codec, DSP and game-loading
checks without the UI. The Linux package is the Windows exe plus the files in `linux/`.

## Credits and licence

- MIX decryption (`src/Formats/CCCrypto.cs`) is ported from
  [World-Altering Editor](https://github.com/Rampastring/WorldAlteringEditor) (GPL-3.0).
- Audio I/O: [NAudio](https://github.com/naudio/NAudio) (MIT). Time-stretching:
  [NWaves](https://github.com/ar1st0crat/NWaves) (MIT).
- File format knowledge from the OpenTS and XCC projects.

Licensed under the **GNU GPL v3**, see [LICENSE](LICENSE). Tiberian Sun and Red Alert 2 are
trademarks of Electronic Arts. This is a fan tool and contains no game data.
