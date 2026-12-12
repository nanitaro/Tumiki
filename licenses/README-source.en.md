# Source code and replacing libraries

[日本語](README-source.md)

## Where to get the source

The Tumiki executables are distributed on GitHub Releases together with the following two source zips. You can get them from the same release page as the executables.

| File | Contents |
|---|---|
| `Tumiki-<version>-source.zip` | The source of Tumiki itself and the submodules (the original NAudio v3.3.0, the patch with Tumiki's extensions in `patches/naudio/`, and vst2sdk). `SOURCE-INFO.txt` lists the commits of Tumiki and the submodules and the build steps |
| `Tumiki-<version>-native-sources.zip` | The upstream source archives of the bundled DLLs, the patched sources with change notices (`prepared-sources/`), the whole of the vcpkg used for the build, the triplet, the replaced ports (`ports/`: patches with security fixes and change notices), `Build-NativeLibs.ps1`, `Test-NativeSourceNotices.ps1`, and `manifest.json` |

## Tumiki and the parts derived from SoX

The parts written for Tumiki are Copyright (C) 2026 nanitaro, under the MIT License. The text is in `LICENSE` at the root of the distribution.
The FIR coefficients derived from SoX remain under LGPL-2.1-or-later, the same license as the source they were transcribed from, and are in `Tumiki.Dither.dll`, separate from Tumiki itself (the source is `src/Tumiki.Dither/SoxDitherFilters.cs`, which retains the original copyright, the source reference, and a description of the changes).
The original file they were transcribed from is kept as `SoX-dither.c`, and the text of the LGPL as `LGPL-2.1.txt`.

`Tumiki.Dither.dll` is in the same folder as `Tumiki.exe` (the same file is also in `PluginHost_x86\` for the 32-bit host). You can modify `src/Tumiki.Dither/`, rebuild it with `dotnet build -c Release`, exit the app, and replace the DLL under the same name. It is not strong-named. Tumiki uses only `SoxDitherFilters.Coefficients(name, sample rate)` and the constants for the method names, so you can change the contents as long as you keep these.

The build steps are in `SOURCE-INFO.txt` and `README.en.md` in `Tumiki-<version>-source.zip`.

## libsndfile and codecs (replacing the DLLs)

The bundled DLLs (`sndfile.dll`, `FLAC.dll`, `ogg.dll`, `vorbis.dll`, `vorbisenc.dll`, `opus.dll`, `libmp3lame.dll`, `mpg123.dll`) are in the same folder as `Tumiki.exe` (the 64-bit plugin host `Tumiki.PluginHost.exe` is in the same folder and uses the same DLLs; they are not included in `PluginHost_x86\` for the 32-bit host).
After exiting the app, you can replace these DLLs with modified ones (x64, same ABI). The libraries also depend on one another, so make sure all the required DLLs are present.

The DLL versions, build conditions, and hashes are in `manifest.json` (`native\win-x64\manifest.json` in the distribution, and inside `Tumiki-<version>-native-sources.zip`).

Each file changed by the patches to libsndfile, LAME, and mpg123 states who changed it, the fact that it was changed, and the date. `ports/<library>/tumiki-modification-notices.patch` adds the notices, and `Test-NativeSourceNotices.ps1` checks them at build time. The notices are also carried over when the MSVC projects of LAME are generated. The LAME port targets MSVC / Windows, and the patch to `include/libmp3lame.sym`, which MSBuild does not use, is not applied.

`prepared-sources/` contains the patched sources of the LGPL libraries as actually built, and the SHA-512 of each archive is recorded in `preparedSources` of `manifest.json`. The original sources and all the patches are also included, so the sources can be reconstructed with the notices. These hashes and the port hashes are verified when the source zips are created.

---

## For distributors (release steps)

When you distribute the executables, **make the complete source corresponding to that build, and the build materials, available from the same place** (section 6 of LGPL 2.1, for `Tumiki.Dither.dll` and the bundled DLLs; the MIT License of Tumiki itself does not require this, but the source of Tumiki is attached as well, since it also serves to provide the source of `Tumiki.Dither`). The source zip that GitHub attaches automatically does not include submodules, so it is not sufficient by itself.

1. Commit all changes (`New-ReleaseSources.ps1` stops if there are uncommitted changes).
2. If you changed the DLL versions, patches, or build settings: run `powershell -File tools\Build-NativeLibs.ps1` and commit the result. Also rebuild if you changed the patches for the change notices.
3. Create the executables: put the output of `dotnet publish Tumiki\Tumiki.csproj -c Release` into `Tumiki-<version>-win-x64.zip`. The distribution is framework-dependent, so users need to install the .NET 11 Desktop Runtime (x64). The x86 version is also needed to use 32-bit plugins.
4. Create the source zips: `powershell -File tools\New-ReleaseSources.ps1 -Version <version>` (output to `.tmp\release\`). The working folder from when the DLLs were built (`.tmp\native-build\`) must still exist. If you deleted it, repeat step 2 (it fetches the same sources again with the same version of vcpkg).
5. Tag that commit (`v<version>`), push it, create a release on GitHub, and attach the three zips.
6. Do not delete the source zips as long as the executables are available.
