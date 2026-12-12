# Tumiki

[日本語](README.md) | English

For detailed instructions, see the illustrated [user manual](https://nanitaro.github.io/Tumiki/index.en.html).
To read it offline, open `manual/index.en.html` from the release package or a local copy of the repository in a browser (or use "Help → Manual" in the app).

Tumiki is a plugin host for Windows that lets you build audio and MIDI routing by connecting nodes.
Wire plugins and devices together to create your own rig.

- Supported OS: Windows 10 / 11 (64-bit)
- Built with: WPF + .NET 11; audio processing is based on NAudio 3.3
- Before running, install the [.NET 11 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/11.0).
- To use 32-bit plugins, you also need the [.NET 11 Desktop Runtime (x86)](https://dotnet.microsoft.com/download/dotnet/11.0).
- Plugins: VST3, VST2, CLAP, LV2, and DirectX (DX / DXi). 64-bit plugins run inside Tumiki; 32-bit plugins run in a separate process (bridge)

## Features

### Connecting
- Place nodes and drag from port to port to connect them. Only ports of the same kind, audio (green) or MIDI (orange), can be connected.
- **Drag from a port and release over an empty area** to open a search box that lists only the nodes that can connect to that port. The node you choose is added where you released and connected right away (a single undo reverts both).
- Select several nodes and **group** them into one subgraph (Ctrl+G; ungroup with Ctrl+Shift+G).
- Copy / paste / duplicate (Ctrl+C / V / D), undo / redo (Ctrl+Z / Ctrl+Y).
- Bypass (Ctrl+B) and mute (Ctrl+M). Switching fades over 10 ms. Instrument plugins cannot be bypassed, so use mute.
- Right-click a connection to delete it, or Alt+click a port to disconnect it.
- Right-click a plugin node and choose "Replace with Another Plugin" to swap it while keeping its connections (ports with the same name). This also works as a substitute for a plugin that can no longer be loaded. The state is not carried over. The operation can be undone.
- **Setlist** ("Setlist..." in the patch row, or "Audio → Setlist" in the menu): a separate window that lists patches in song order and switches them with large buttons or keys (← / → or PageUp / PageDown for previous / next, number keys 1-9 for that number). You can put it on another monitor, and it remembers its position and size. It has notes for each song, reordering (▲ / ▼), a lock against accidental operation (stops only buttons and keys; MIDI and OSC still work), and "Wrap around at the ends" (by default it stops at the last one). Reordering changes which MIDI program change number (PC n) corresponds to which patch.
- **Performance View** ("Audio → Performance View" in the menu): a separate window that shows only what you need during a live show or stream, in a large, easy-to-read layout. You can arrange level meters, loudness meters, gains, plugin and effect knobs, mute / bypass buttons, and plugin editors (only 64-bit plugins running inside Tumiki; plugins in a separate process, such as 32-bit ones, get an "Open in Window" button) as tiles. F11 toggles full screen. In edit mode you can add tiles and reorder them by dragging (or with ▲▼), and you can right-click the title of a plugin editor to choose its display scale (shared with the normal editor window). In "show" mode the layout cannot be changed. "Lock" also disables the knobs and buttons.
- When you switch patches, nodes with the same settings are not recreated (no reloading, no cut-off reverb tails), and the output fades briefly during the switch (the length can be changed in the "MIDI Switch..." window; the default is 30 ms).
- For troubleshooting, "Options → Write Log" writes a log to a file (off by default; daily files in UserData\logs, kept for 14 days). It records startup and exit, plugin loading, bridge crashes, engine start and stop, saving and loading, and unhandled exceptions. "Open Log Folder" opens the location.
- Name nodes with "Rename" in the right-click menu or F2 (can be undone). The name is also used to refer to the node from external control (OSC).

### Nodes
| Category | Nodes |
|---|---|
| Input / Output | Audio Input, Audio Output, MIDI Input, MIDI Output |
| Processing | Gain, Mixer, Timing Offset (delays audio and MIDI by the same time), Comment / Frame (notes on your wiring; a frame lets you move the nodes inside it together) |
| Effects | Compressor, Limiter, Gate, De-esser, Transient Shaper, Automatic Gain Control (AGC), Reverb, FDN Reverb, Delay, Chorus, Flanger, Phaser, Tremolo, Saturation, Bit Crusher, Stereo Width, Pan, Mono Maker, DC Blocker, Pitch Shift, Noise Suppression, Comfort Noise, 4-Band EQ, Stereo Tool |
| MIDI Tools | Channel Remap, Channel Filter, Transpose, Velocity, Keyboard Split, CC Remap, Arpeggiator, MIDI Reset (sends GM / GM2 / GS / XG and other resets) |
| Files | File Player, File Recorder, MIDI File Player, MIDI File Recorder |
| Analysis / Display | Level Meter, Loudness Meter (LUFS / LRA / True Peak), Analyzer (spectrum / waveform), MIDI Monitor |
| Generators | Test Tone, SoundFont Player, Metronome, On-screen Keyboard |

- The node list on the left can be filtered by category, favorites (★), and recently used. The search box finds nodes by their English or Japanese names and by aliases.
- **Ctrl+K** searches nodes and plugins together and adds them (↑↓ to select, Enter to add).
- Plugins can be filtered by vendor, type, format, and tag. You can give them ★ and tags, and save the state of a sound as a user preset.

### Audio and MIDI
- Supported sound APIs: WinMM, DirectSound, WASAPI (shared / exclusive / loopback), and ASIO. MIDI uses WinMM and WinRT.
- One master output device drives the whole audio graph. You can choose the bit depth (32-bit float, or 32- / 24- / 16-bit PCM) and dither (TPDF, noise shaping, and others).
- "WASAPI Process Loopback" captures only the sound of other apps (everything except Tumiki / a chosen window / a chosen executable).
- "Timing" in the MIDI Input node selects how MIDI is received. "Stable" (default) keeps the intervals at which messages arrived, so there is no jitter, but the latency is a little longer. "Low latency" uses incoming MIDI right away, so it sounds sooner on average, but the timing jitters by the audio processing interval (about 10 ms with WASAPI shared). Switching while running does not interrupt the sound. Neither setting reduces the latency of the audio buffer (shorten the buffer and block for that).
- SysEx (GM / GS / XG resets, etc.) also passes through. The MIDI Monitor shows the contents with names.
- Instruments with several ports (such as S-MU2000) show one MIDI input per port.
- There is a transport with tempo and time signature, and it can send MIDI clock or follow it (sync to an external device).
- When there is no sound or the sound drops out, the warning area at the bottom of the window shows the count and the cause, such as buffer underflows.

### External control (MIDI / OSC)
With "Options → External Control (OSC / MIDI)" in the menu, you can control the following from outside Tumiki: mute / bypass, gain (Gain node), play / stop, tempo, panic, and patch switching (by number, and next / previous).
- **MIDI:** Map CCs and notes to actions. Click "Learn" and move the knob or button you want to map, and its number is learned (while the engine is running and the device is open).
- **OSC (UDP, default port 9000):** The addresses are fixed.
  `/transport/play` `/transport/stop` `/transport/toggle`, `/tempo <BPM>`, `/panic`, `/patch <number (from 0)>`,
  `/patch/next` and `/patch/prev` (next / previous patch), `/node/<node name>/mute <0|1>` and `/node/<node name>/bypass <0|1>` (toggles without an argument), `/node/<node name>/gain <dB>`.
  Spaces in node names are read as `_` (e.g. "Vocal Gain" → `/node/Vocal_Gain/mute`).
- By default, OSC is received **only from apps on this PC**. To use a tablet or another device, turn on "Also receive from other devices on the network (tablets, etc.)" (any device on the same network can then send, so use it only on a trusted network; Windows Firewall may ask for confirmation when you turn it on).
- While following an external MIDI clock, play / stop and tempo actions are ignored.

### SoundFont Player
- "Generators → SoundFont Player" plays SF2, SFZ, and single WAV files by MIDI. It has one MIDI input port (16 channels) and two audio output ports, L / R.
- Choose a sound file, connect a MIDI input or the on-screen keyboard to it, and connect L / R to an audio output. You can set the volume and maximum polyphony; for SF2, the initial bank / program of each channel and the drum settings; and for WAV, the root key.
- Samples referenced by SFZ can be WAV or any format that the bundled libsndfile can read (FLAC / Ogg / Opus, etc.). Samples that cannot be read produce a warning, and if there are no playable regions, an error. "Reload" reads the file again after you fix it.
- After a successful load, open a separate window from "Preset List" (SF2) / "Instrument Layout" (SFZ) to the right of the count. You can search and browse banks, programs, and names for SF2, and regions, key ranges, keyswitches, CC conditions, and so on for SFZ. Selecting a row does not change the sound. The list window closes when the sound file is reloaded or replaced, or the node is deleted.
- The sound file is saved as a reference to an external file. Keep the samples and include files referenced by an SFZ in their original folder layout as well. All samples are loaded into memory, so large instruments use a corresponding amount of memory.
- "Initialize" clears notes, reverb tails, and the performance state, and returns to the configured initial programs and drum settings (for SFZ, the instrument's initial CCs). The sound file is not reloaded. While the engine is running, this takes effect at the start of the next processing block.
- When a GM SYSTEM ON, GM2 SYSTEM ON, GS RESET, SYSTEM MODE 1 (MODE-1), or XG SYSTEM ON SysEx is received, the player returns to a common standard initial state at the position where it was received. In this case the initial programs and drum settings in the settings pane are not applied; the bank / program of all channels return to 0 and drums to channel 10. The saved settings are not changed.
- SF2 supports the GS rhythm part SysEx (`USE FOR RHYTHM PART`: 0 = normal, 1 and 2 = drums) and the XG part mode SysEx (`PART MODE`: 0 = normal, 1-5 = drums). Parts 1-16 are treated as the MIDI channels with the same numbers, and the setting applies to notes after the position where it was received. The kit is selected by the program change of each channel. An explicit setting takes priority over "Default Drum Channel" and the automatic recognition of banks 120 / 127, and a normal setting can also make ch 10 melodic. Initializing clears the explicit settings. Editing or sharing individual drum maps and changing a part's receive channel are not supported.
- The instrument features and the range of MIDI support follow NAudio.Sampler. SFZ uses the same instrument on all channels. Complete reproduction of GS / XG specific sound sets and part configurations, and polyphonic aftertouch, are not supported.

### Recording and files
- For the File Player and the MIDI File Player, choose either "Play while the engine runs" or "Play only while transport plays" (the latter is the default). The former plays from the beginning each time the engine starts, regardless of transport play and stop. The recorder nodes use the same wording: "Record while the engine runs" and "Record only while transport plays".
- Audio recording: WAV, AIFF, FLAC, MP3, AAC, M4A, WMA, Ogg Vorbis, Opus, and others. Existing files are not overwritten; recordings go to a new file with a number added to the name.
- MIDI files: standard MIDI files (.mid) can be played and recorded. Playback normally follows the tempo on the screen (if you choose "Follow the file's tempo", the tempo changes in the file are applied to the tempo on the screen; only one node can do this, and while an external MIDI clock is received, the external clock takes priority). For recording, you can choose the resolution (96 / 120 / 480 / 960 / 1920), and the file is written when you turn recording off (or stop the engine). In addition to channel messages such as notes and CCs, SysEx (GM / GS / XG resets, etc.) is recorded (system messages such as MIDI clock, start, and stop are not). The recording checkbox is either "Record while the engine runs" or "Record only while transport plays", the same as for audio recording. If recording is merely turned on, "Waiting" is shown; when recording actually starts, it changes to a red "● Recording" (with the elapsed time and the number of recorded events).

### Safety
- **Panic** (Ctrl+Shift+P): stops all sounding notes without stopping the engine.
- **Autosave**: saves every 3 minutes. If Tumiki did not exit normally, it asks at the next startup whether to recover.
- "*" in the title indicates unsaved changes.
- If a 32-bit plugin crashes, Tumiki keeps running (only that node goes silent, and you can restart it).
- If Tumiki itself crashes while loading a plugin, it tells you at the next startup and no longer loads that plugin automatically (the node is placed without sound, keeping its connections and previous state). You can unblock it in the node settings or in "Options → Blocked Plugins".
- Opening a project received from someone else does not do dangerous things on its own. Only plugins found by a scan (those in the plugin list) are loaded. Plugins in other locations are placed as silent nodes that keep their connections and state (add the location to the search folders and scan again, or use "Trust and Load" in the node settings to load them). For projects that contain armed recorders, OSC reception from the network, or files on the network (`\\server\share\…`, URLs, etc.), Tumiki asks for confirmation before opening, and "Open Safely" opens the project with these disabled. It does not ask about files you saved yourself as long as their contents have not changed.
- The MIDI File Recorder writes to `.mid` if the extension of the destination is not `.mid` / `.midi`.
- Put the Tumiki folder in a place where other users cannot write (to keep the settings in `UserData` from being tampered with).
- "*" is also added to the title when you move a knob in a plugin's editor (values are checked every 0.5 seconds while the editor is open; internal changes that do not appear in the values cannot be detected).

## Sound when the engine stops

When you stop the engine, sounding notes do not cut off immediately; they fade out over about one second through the instrument's release and reverb. When you start it again, the notes from before the stop do not keep sounding.
(When stopping, Tumiki deactivates and reactivates the plugins and sends all-notes-off and similar messages to all channels. Whether reactivation silences voices immediately depends on the plugin.)

## Usage

1. Start `Tumiki.exe`.
2. Look for plugins in the "Plugins" tab on the left (the first time, you can add places to search with "Options → Plugin Search Folders" in the menu).
3. Place nodes, connect them, and click **Start Engine** (F5).
4. Files are saved as `.tumiki` (JSON).

The display language can be chosen in "Options → Language / 言語" (takes effect after restarting Tumiki). "Help → Manual" opens the manual in the display language.

### Shortcuts
| Key | Action |
|---|---|
| Ctrl+N / O / S / Shift+S | New / Open / Save / Save As |
| F5 | Start / stop the engine |
| Ctrl+Shift+P | Panic |
| Ctrl+K | Search and add |
| Ctrl+Z / Ctrl+Y (Ctrl+Shift+Z) | Undo / Redo |
| Ctrl+B / Ctrl+M | Bypass / Mute |
| Ctrl+G / Ctrl+Shift+G | Group / Ungroup |
| Ctrl+C / V / D | Copy / Paste / Duplicate (on the canvas) |
| F2 | Rename the selected node |
| Delete | Delete the selected nodes |
| Double-click a plugin node | Open the editor (the generic editor for plugins without one) |

## Limitations

- Support for VST2 auxiliary buses is limited to naming them from the pin labels and passing audio only while they are connected.
- DirectX plugins (DX = effects, DXi = instruments):
  - They are found from their registration in Windows (CakewalkPlugIns and MfxSoftSynths in the registry). The search folder settings are not used. 32-bit plugins run in a separate process.
  - The editor is the plugin's property page. It cannot be resized, and the display scale is limited to "Automatic" and "Let Windows scale it" (there is no interface for sending a scale to the plugin).
  - There are no programs (program changes are passed as MIDI, handled by the program map, or ignored). Presets are saved in Tumiki's own format (.tumikidx).
  - The transport's tempo and time signature are updated for every block and passed to DXi plugins (and DX plugins that use the tempo). We confirmed that the tempo-synced echo interval of Cakewalk Tempo Delay follows the tempo. The song position and whether the transport is playing are not passed (MFX has no interface for this).
  - Live MIDI (notes, CCs, etc.) is passed to DXi plugins with a time resolution of 1 tick (about 25 samples at 120 BPM and 48 kHz), but whether the time is used is up to the plugin. The EDIROL Hyper Canvas DXi and Synth1 DXi we tested do not follow the time of live MIDI and play it at the start of the next buffer (the offset is at most the length of an audio block; shortening the block reduces it).
  - Short messages (notes, CCs, etc.) and SysEx (GM / GS / XG resets, etc.) are passed to DXi plugins. Whether SysEx is used depends on the plugin (we confirmed that EDIROL Hyper Canvas DXi follows the master volume SysEx).
  - When the engine stops, sounding notes fade out over about one second and do not keep sounding after a restart (confirmed with Synth1 DXi).
  - **Panel Size of Synth1 DXi** ("opt → Panel Size") takes effect when you **close and reopen the editor** after changing it (as its documentation says; it does not change while the editor is open). This DXi (v1.07) saves its settings in the Windows registry (HKLM), so the bridge that runs 32-bit plugins has Windows virtualization enabled. Writes are stored in a per-user area (`HKCU\Software\Classes\VirtualStore`) and are kept after restarting Tumiki. **To restore the original settings, delete `HKCU\Software\Classes\VirtualStore\MACHINE\SOFTWARE\WOW6432Node\Daichi\Synth1`.** Settings that old 32-bit plugins write to HKLM or Program Files are likewise stored in the per-user VirtualStore (files in `%LOCALAPPDATA%\VirtualStore`).
- CLAP plugins:
  - CLAP has no "programs", so the list of presets reported by the plugin (preset-discovery) is shown as programs (only when the plugin has both preset-discovery and preset-load). You can switch them with the selector at the top of the editor window (hidden by default; right-click the title bar to show it), the generic editor, or program changes (with the method "Load preset (CLAP)"). The list is created in the background after the plugin is loaded (confirmed with Surge XT: about 3,000 presets in around one second). When you change presets in the plugin's own editor, the selector follows only if the plugin reports the change (Surge XT does not, so it does not follow).
  - Some plugins (such as Surge XT) cannot open presets when placed in a folder whose path contains Japanese characters. If opening fails, Tumiki tries again with a path in the Windows (ANSI) character encoding.
  - Presets are saved in Tumiki's own format (.tumikiclap), because CLAP has no standard format.
  - Auxiliary inputs (sidechain, etc.) receive silence even when not connected (the CLAP specification has no convention for disabling ports).
  - For plugins that change their port configuration while running, the previous configuration stays in use until the node is reloaded.
  - SysEx output by a plugin is not received (only short messages such as notes and CCs are received and passed on).
- LV2 plugins (effects, instruments, and MIDI effects):
  - By default, Tumiki searches `%APPDATA%\LV2`, `Common Files\LV2` (64-bit and x86), and the locations in the environment variable `LV2_PATH`. Scanning only reads the bundle descriptions (.ttl) and does not load DLLs. The 64-bit and 32-bit versions of the same plugin are told apart by their folders, and 32-bit versions run in a separate process.
  - Only plugins with a Windows UI (ui:WindowsUI) can open their own editor. For others (X11, GTK, Qt, external windows) and for plugins without a UI, use the generic editor. The display scale options from 100% to 200% are offered only for UIs that declare that they accept a scale factor (ui:scaleFactor). For UIs without that declaration (JUCE-based ones such as ADLplug, and x42's dpl, among others), only "Auto" and "Let Windows scale it" are available. To show such a UI larger, choose "Let Windows scale it" (it becomes slightly blurry). JUCE-based UIs decide how to draw from the DPI handling in effect when the plugin was created, so switching between "Let Windows scale it" and the other options recreates the plugin (its state is kept; the plugin's sound is interrupted for a moment while switching).
  - The plugin's presets (LV2 pset) are shown as programs. Plugins without presets that have the KXStudio programs extension (such as ADLplug) show those sounds instead. Program changes can switch them with the method "Load preset (LV2)". When a plugin runs in a separate process, the list of program names is not shown, as with other formats (switching by number still works).
  - Presets are saved in Tumiki's own format (.tumikilv2).
  - Not supported: connecting CV ports (inputs get their default values, outputs are discarded), the old event extension, dynmanifest, and plugins that require a fixed block length. 32-bit instruments and plugins whose parameters exist only as patch:writable have not been tested, because no such plugins were available.
- Each bridge runs one plugin.
- The inside of a subgraph cannot be edited in place (ungroup it first).
- The File Player keeps the whole file in memory, so files are limited to 20 minutes.
- The timing accuracy of MIDI sent to external devices depends on the OS and the device.
- With WASAPI exclusive, some devices stop sending notifications when the buffer is long (a problem on the device side). In that case, shorten the buffer length.

## Building

```
git submodule update --init                    # once after cloning (fetches NAudio and vst2sdk)
powershell -File tools\Apply-NAudioPatch.ps1   # once after cloning (applies the NAudio extensions)
dotnet restore Tumiki.slnx
dotnet build Tumiki.slnx
dotnet test --project tests\Tumiki.Tests
```

Tests that use real plugins run once you copy `tests\test-plugins.template.jsonc` to `tests\test-plugins.jsonc` and enter where your plugins are installed (this file is not tracked by git). Tests for plugins that are not listed or not found are skipped.

To create a distribution, use `dotnet publish Tumiki\Tumiki.csproj -c Release` instead of `dotnet build`.

Building and publishing generate `Clear-FileDialogHistory.ps1`, with the ClientGuids from the app's source embedded, and place it in the same folder as `Tumiki.exe`. To delete the remembered last folders, positions, and sizes of the file dialogs, exit Tumiki and run `powershell.exe -NoProfile -STA -File .\Clear-FileDialogHistory.ps1` in that folder. With `-WhatIf`, it only shows what would be deleted. Neither administrator rights nor the source files are needed.

Tumiki's extensions are applied to NAudio (a submodule) as a patch file (`patches/naudio/`). For details, see [`patches/naudio/README.md`](patches/naudio/README.md) (in Japanese).

The Release distribution is framework-dependent. Before running, install the [.NET 11 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/11.0). To use 32-bit plugins, you also need the [.NET 11 Desktop Runtime (x86)](https://dotnet.microsoft.com/download/dotnet/11.0).

The x64 plugin host is placed in the same folder as `Tumiki.exe` and shares the dependency DLLs with it. The x86 host and its dependency DLLs are placed in `PluginHost_x86/`.

### Updating the version

The version is managed in one place, `<Version>` in `Directory.Build.props`. The initial value is `0.1.0`.
For a release, increase the major version for incompatible changes, the minor version for new features, and the patch version for bug fixes (`major.minor.patch`).
After you update it and build or publish, it is reflected in the version information of the executable and in "Help → Version". The window shows the version to the right of `Tumiki`.
Use the same version for the release tag, the names of the distributed files, and `-Version` when creating the source zips.

### Source and distribution of the native DLLs

The DLLs used to read and write files (`sndfile.dll`, `FLAC.dll`, `ogg.dll`, `vorbis.dll`, `vorbisenc.dll`, `opus.dll`, `libmp3lame.dll`, `mpg123.dll`) are built with vcpkg from pinned upstream sources. The security fixes in the upstream development version are applied to libsndfile 1.2.2 (`build/native/ports/libsndfile/`). The library versions (per vcpkg port), the SHA-256 of the DLLs, the SHA-512 of the source archives, the vcpkg commit, and the build conditions are recorded in `native/win-x64/manifest.json`. For the full license texts, see `licenses/` and `THIRD-PARTY-NOTICES.en.txt`.

To replace the DLLs, exit Tumiki and replace the DLLs next to `Tumiki.exe` with modified x64 versions (same ABI). The DLLs that the libraries depend on must be present as well.

For each release, the corresponding `Tumiki-<version>-source.zip` and `Tumiki-<version>-native-sources.zip` are provided in the same place as the zip of the executables. They are created with `powershell -File tools\New-ReleaseSources.ps1 -Version <version>`. Updating the native DLLs requires the Visual Studio C++ desktop development environment, git, and a network connection. Run `powershell -File tools\Build-NativeLibs.ps1` to rebuild the DLLs, update the generated manifest and the license notices, and then create the source zips. For the detailed license conditions, see `licenses/README-source.en.md`.

## License and third-party software

Copyright (C) 2026 nanitaro

The parts written for Tumiki are provided under the **MIT License**. For the full terms, see [LICENSE](LICENSE). There is no warranty.
You can read the license text and the third-party notices in the app from "Help → Version".
The third-party parts are subject to their own terms. See [THIRD-PARTY-NOTICES.en.txt](THIRD-PARTY-NOTICES.en.txt) and [licenses/](licenses/).
Separate terms of use apply to the Microsoft Windows SDK .NET components used for WinRT MIDI. The terms are shown at the first startup.
The noise shaping coefficients derived from SoX remain under LGPL-2.1-or-later, the same license as the source they were transcribed from, and are in `Tumiki.Dither.dll` (source in `src/Tumiki.Dither/`), separate from Tumiki itself.
The license documents are included in the build and publish output.
On GitHub Releases, the corresponding source of Tumiki (`Tumiki-<version>-source.zip`) and the source of the bundled DLLs (`Tumiki-<version>-native-sources.zip`) are attached to the same release as the executables. For how they are created, see "Source and distribution of the native DLLs" above and `licenses/README-source.en.md`.

VST is a registered trademark of Steinberg Media Technologies GmbH.
ASIO is a trademark of Steinberg Media Technologies GmbH.
