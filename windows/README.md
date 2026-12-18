# DesignThrone for Windows

Use 64-bit Windows 10/11 with .NET Framework 4.8 or newer. If you already have the portable ZIP, extract the whole folder and open `DesignThrone.exe`. Keep `vxcore.dll` and the `Tools` folder alongside it. See the [first edit and shortcuts](Packaging/Quick-start.txt) guide.

GitHub's **Download ZIP** contains source, not a ready-to-run app. To build the unsigned installer and portable ZIP, use Ubuntu or Ubuntu under WSL. The installer uses a 32-bit NSIS launcher; the app, native engine and media tools are x64.

## Prerequisites

```bash
sudo apt-get update
sudo apt-get install -y g++-mingw-w64-x86-64 binutils-mingw-w64-x86-64 mono-devel nsis zip unzip p7zip-full curl python3
```

`mono-devel` must provide the .NET 4.8 reference assemblies used by `mcs -sdk:4.8`. The verifier needs a 7-Zip build with support for NSIS installers. If `7z t` reports that the installer cannot be opened, use a distribution build with NSIS archive support; do not skip that check.

## Build

Run from the root of the repository:

```bash
bash windows/build.sh
bash windows/verify.sh "$PWD/build/windows"
```

The downloads appear in `build/windows/`. If using WSL, run `explorer.exe build/windows` and copy the installer or portable ZIP to Windows before testing. To build with a locally cached copy of the pinned FFmpeg archive instead:

```bash
FFMPEG_ZIP="$HOME/Downloads/ffmpeg-9.1-essentials_build.zip" bash windows/build.sh
```

An explicitly supplied output directory must be absolute. Paths containing spaces are supported when quoted. Use a dedicated output directory: successful builds replace its `staging` directory and the two named downloads. Other output-directory files are preserved. Source directories and `/tmp/dt-pack` are rejected as output destinations.

When `FFMPEG_ZIP` is set, the script reads that existing archive without changing it; an invalid or missing archive fails rather than silently downloading another. When the variable is unset or empty, the script downloads the pinned `Original package` URL from `Packaging/Third-party.txt` using HTTPS. In both cases it verifies the exact SHA-256:

```text
b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd
```

The live checksum endpoint is not used. Changing the reviewed media release requires updating the notice and explicitly reviewing the hard-coded pin in `build.sh`.

The script uses `unzip -j` to extract only `ffmpeg.exe`, `ffprobe.exe`, `README.txt` and `LICENSE` into `Tools`. It copies `../LICENSE` as `LICENSE.txt` and the three existing packaging text/config files. The native bridge deliberately includes `core/src/c_api.cpp`, so that source is not compiled a second time.

Compilation uses these commands, where `staging` denotes the absolute temporary payload directory:

```bash
x86_64-w64-mingw32-g++ -std=c++20 -O2 -static -shared -Wl,--export-all-symbols -s \
  -I../core/include Native/bridge.cpp \
  ../core/src/{arith,model,project_io,time,timeline}.cpp -o staging/vxcore.dll
mcs -sdk:4.8 -langversion:7.2 -optimize+ -platform:x64 -target:winexe \
  -win32icon:Packaging/DesignThrone.ico -r:System.Windows.Forms -r:System.Drawing \
  -r:System.Web.Extensions -out:staging/DesignThrone.exe App/*.cs
makensis -DPAYLOAD=ABSOLUTE_PAYLOAD -DOUTPUT=ABSOLUTE_SETUP_PATH Packaging/Installer.nsi
```

Once compilation finishes, installer compression and portable ZIP compression run concurrently against the same immutable payload. The script waits for both and publishes products only when both succeed. Temporary files are cleaned on exit; the staged payload remains after success.

## Outputs

```text
OUTPUT_DIRECTORY/
  DesignThrone-1.1.0-Setup-x64.exe
  DesignThrone-1.1.0-Portable-x64.zip
  staging/
    DesignThrone.exe
    DesignThrone.exe.config
    vxcore.dll
    LICENSE.txt
    Quick-start.txt
    Third-party.txt
    Tools/
      ffmpeg.exe
      ffprobe.exe
      README.txt
      LICENSE
```

The portable ZIP contains exactly these ten files under one top-level `DesignThrone` folder. Extract the entire folder before launching the app. Setup additionally generates an uninstaller and shortcuts according to the existing installer script.

## Verify

```bash
bash windows/verify.sh "$PWD/build/windows"
```

The verifier performs `7z t` on both downloads, extracts them into a temporary directory, and compares SHA-256 hashes for every required file between installer and ZIP. If `staging` is present, each hash must also match the corresponding staged file. It rejects missing, ambiguous, empty or unexpected portable payload files.

It checks PE signatures, x64 architecture and expected GUI/console/DLL flags, the managed app's CLR flags and `mscoree.dll` import, the native ABI exports used by the app, and imports of the native/media binaries and x86 NSIS launcher. Only known Windows system DLLs and Windows API-set DLLs are allowed; external GCC or FFmpeg runtime DLL dependencies fail. The verifier does not execute Windows binaries and does not replace a Windows install, launch, playback or export smoke test.

The bundled media tools have separate licensing requirements. Review `Packaging/Third-party.txt` and its corresponding-source guidance before public distribution. No commits or pushes are made by either script.
