# FFmpeg in Preview 54

[Download the exact CLI, source and license package](../third_party/ffmpeg-9.1-lgpl-win-x64.zip) · [Capture and playback](MEDIA.md) · [Build the Windows application](CSHARP_PREVIEW.md#build-and-test)

## Use the built-in helper

The Windows x64 app includes a static [FFmpeg](https://ffmpeg.org/) 9.1 command-line program under the [GNU Lesser General Public License, version 2.1 or later](https://spdx.org/licenses/LGPL-2.1-or-later.html). Select **Tools → Camera & microphone… → Find devices**. There is no installer, online download or administrator prompt. The application does not open a camera or microphone until you choose the device and start preview.

Only **Find devices** needs to prepare the bundled helper. It writes one verified `ffmpeg.exe` to `%LOCALAPPDATA%\NMEA2000Diagnostics\Media\<SHA256>\` and checks the file again before each launch. The app does not search the current directory, the recording folder, installed software or `PATH` for an executable. Replay, offline MCP, ordinary bus capture and opening the license dialog do not require extraction.

If the cache is damaged, close the app and move the damaged file out of that cache folder. The next **Find devices** recreates it. If local policy prevents running programs from the user profile, ask the administrator for an approved location and use **Change FFmpeg…**. No security settings need to be changed by this app.

### Replacement builds

Choose **Change FFmpeg…** in the camera window to select a trusted local replacement named `ffmpeg.exe`. Find devices again. The selection lasts for that window. **Use bundled FFmpeg** returns to the included CLI. This also lets you test a modified or relinked build without changing the app or the cache. An operator-selected build may have different capabilities or license terms.

## Source and notices

Open **Tools → FFmpeg license & source…** and choose **Save source package…**. This saves the complete package, including source, to a new ZIP even when the computer is offline. The same archive is available through the command line. In PowerShell, from the project directory, choose a new output name.

```powershell
$exe = (Resolve-Path .\dist\NMEA2000Diagnostics-2.0.0-preview.72-win-x64.exe).Path
$job = Start-Process -FilePath $exe -ArgumentList '--export-ffmpeg','ffmpeg-package.zip' -WorkingDirectory $PWD.Path -WindowStyle Hidden -Wait -PassThru
if ($job.ExitCode) { throw 'Export failed. Check that the output file does not exist.' }
```

![License dialog with offline source export](screenshots/preview54-license.png)

The helper runs in a separate process. The application exchanges command-line arguments and ordinary JPEG and PCM streams through pipes. Static linking takes place inside the FFmpeg CLI. The .NET application has no FFmpeg library dependency. FFmpeg is copyright 2000–2026 the FFmpeg developers. This software is based in part on the work of the Independent JPEG Group.

The ZIP contains the original FFmpeg release archive, its detached signature, the public release key, the complete LGPL text, upstream licensing details, IJG and toolchain notices, a build script, a build report, the Windows import list and SHA-256 checksums. The source includes the CLI and all FFmpeg libraries needed to rebuild it. The upstream release tree also contains optional source code under other licenses. Those optional GPL and nonfree components were disabled. FFmpeg is the only bundled media executable. No FFmpeg DLL, ffplay, ffprobe, compiler or installer is shipped.

The original build used the published [FFmpeg release and signing instructions](https://ffmpeg.org/download.html). The source was verified with the FFmpeg release key `FCF986EA15E6E293A5644F10B4322F04D67658D8`. The [build script](../build/ffmpeg/build-static.sh) selects Windows DirectShow, generated test sources, raw and MJPEG video, PCM audio and the required format filters. Automatic external library detection, shared FFmpeg libraries, GPL components, version 3 mode, nonfree components and networking are disabled. The sole enabled media protocol is `pipe`. The Windows executable imports only Windows system and Universal CRT components.

| Artifact | SHA-256 |
| --- | --- |
| [Original unmodified source](https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz) | `1A4D394AE63D190A526CD052EB4415C156B5C5E2DF37EFAB41A7DE0B8FDE2433` |
| Static `ffmpeg.exe` | `48FF245DDC8F086925E0393CBB314E456ED014D8E6E1389B86E498AF0596420C` |
| Complete ZIP | `82428AD4C6DABC103B50101C4BBFB53DADCEE649E328FF02E7A81CFF87BDB96A` |

## Packaging and redistribution

1. Keep the pinned ZIP in `third_party` with the source checkout. The desktop and integration tests verify its SHA-256 during the build. They use the same embedded resource. Compiling the .NET app needs no native toolchain.
2. Keep the complete package, notices and source export in the executable. If you publish a release, offer the matching ZIP beside it on the same host. Include the FFmpeg credit, LGPL link and a direct link to the matching package on the download page. Keep those files for each version.
3. Preserve FFmpeg's license, warranty disclaimer, attribution and rights to modify, relink, redistribute and debug changes, including in any installer, translations or future application terms. See the [FFmpeg licensing guidance](https://ffmpeg.org/legal.html), [LGPL sections 4–6](https://spdx.org/licenses/LGPL-2.1-or-later.html), [MinGW-w64 runtime notices](../build/ffmpeg/COPYING.MinGW-w64-runtime.txt) and [GCC runtime exception](../build/ffmpeg/COPYING.RUNTIME).
4. When updating FFmpeg, verify the upstream signature and inspect the license and any external libraries again. Use the complete corresponding release source with a fresh build directory. Follow [the rebuild procedure](../build/ffmpeg/REBUILD.txt). Do not substitute a system or third-party binary into the package.

For a maintainer rebuilding 9.1, `$work` holds the signed archive, `.asc` signature, `ffmpeg-devel.asc` and the freshly built `ffmpeg-9.1` source directory. Use PowerShell 7.4 or newer with GNU objdump available. Choose an unused destination.

```powershell
.\build\ffmpeg\New-Bundle.ps1 -Work $work -Destination .build\candidate-ffmpeg.zip
```

Review the complete archive, source, flags, license output and import table before replacing the package and updating [the pinned hashes](../build/ffmpeg/Bundle.targets). The maintainer script packages a fixed list of files. Do not copy the whole build directory. Compiler outputs can include additional programs used only during compilation.

## Release verification

The Preview 54 Windows x64 build passed all 73 suites, including load tests, and the legacy recording round trip. The isolated executable passed the offline FFmpeg and launch checks. The copy in `dist` passed the same FFmpeg checks, all 31 offline MCP tool schema checks, the desktop connection tests and synthetic JPEG and WAV retrieval over MCP. The exported archive matched the package in `third_party` byte for byte. An independent build check rejected a substituted package.

Run `.\build\Test-FFmpegBundle.ps1` against the Windows release. The G07 release gate also runs this check on its isolated EXE. The test exports the package to an empty folder, verifies both checksums, checks the license and DirectShow capability, and produces synthetic JPEG and mono PCM with only Windows system directories on `PATH`. Integration tests exercise concurrent first use, detection of cache damage, the operator dialog, generated capture, synchronized replay and MCP access. These tests never enumerate or start physical cameras or microphones. Device drivers, microphone playback and timing accuracy on a vessel still require hardware qualification.
