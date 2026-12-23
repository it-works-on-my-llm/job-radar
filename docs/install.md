# Installing Job Radar

Job Radar is free and works on Windows, macOS and Linux. Downloads are on the
[Releases page](https://github.com/it-works-on-my-llm/job-radar/releases), starting with the
first release.

Job Radar runs only while it's open. Nothing starts by itself: no startup entry, no scheduled
task, no background service.

## Which file do I need?

In the file names below, `X.Y.Z` is the version number.

| Your computer | Download |
|---|---|
| Windows on an Intel or AMD processor (most PCs) | `JobRadar-X.Y.Z-win-x64-setup.exe`, or the portable `JobRadar-X.Y.Z-win-x64.zip` |
| Windows on an Arm processor (such as Snapdragon) | `JobRadar-X.Y.Z-win-arm64-setup.exe`, or the portable `JobRadar-X.Y.Z-win-arm64.zip` |
| Mac with Apple silicon (M1 or later) | `JobRadar-X.Y.Z-osx-arm64.dmg` |
| Mac with an Intel processor | `JobRadar-X.Y.Z-osx-x64.dmg` |
| Linux on x86-64 (most PCs) | `JobRadar-X.Y.Z-linux-x64.AppImage`, or `JobRadar-X.Y.Z-linux-x64.tar.gz` |
| Linux on Arm 64-bit | `JobRadar-X.Y.Z-linux-arm64.AppImage`, or `JobRadar-X.Y.Z-linux-arm64.tar.gz` |

To find out which processor you have:
- **Windows:** Settings > System > About, "System type".
- **Mac:** Apple menu > About This Mac, "Chip" or "Processor".
- **Linux:** run `uname -m` (`x86_64` or `aarch64`).

## Windows

Job Radar needs Windows 10 or later.

### The installer

1. Run `JobRadar-X.Y.Z-win-x64-setup.exe` (or the `arm64` one) and follow the steps.
   - It installs for your user account only, so you don't need to be an administrator.
   - It adds Job Radar to the Start menu. A desktop shortcut is optional.
2. To uninstall, remove Job Radar like any other app in Settings > Apps.

### Warnings for an unsigned app

Job Radar isn't signed with a code-signing certificate yet, so Windows may warn you before it
runs. Only go ahead if you downloaded the file from this project's Releases page.

- **Microsoft Defender SmartScreen** may show a warning titled **"Windows protected your PC"**.
  Click **More info**, then **Run anyway**. Your organization's policy can prevent this. (Sources:
  [Microsoft, SmartScreen reputation for apps](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
  and [Carleton College help desk, Windows SmartScreen](https://stolafcarleton.teamdynamix.com/TDClient/2092/Carleton/KB/Article/136384/Troubleshooting-Windows-Smart-Screen-Protection).)
- **Smart App Control**, if it's turned on, blocks unsigned apps. There's no way to allow a single
  app. The only way to run Job Radar is to turn Smart App Control off in the Windows Security app.
  Recent Windows updates let you turn it back on later without reinstalling Windows. (Source:
  [Microsoft, Smart App Control FAQ](https://support.microsoft.com/en-us/topic/what-is-smart-app-control-285ea03d-fa88-4d56-882e-6698afdb7003).)
  If you'd rather keep it on, wait for a signed release.

### The portable zip

Extract `JobRadar-X.Y.Z-win-x64.zip` (or the `arm64` one) anywhere you like, and run
`JobRadar.App.exe` from the extracted folder. The same warnings can appear. To remove it, delete
the folder.

## macOS

Some releases don't include macOS files. If you don't see a .dmg on the Releases page, there's no
macOS download for that version.

Job Radar needs macOS 13 (Ventura) or later.

1. Open the `.dmg` and drag **Job Radar** to the **Applications** folder.
2. Open Job Radar from Applications. The first time, macOS says it can't open the app.
   - Job Radar isn't notarized by Apple yet, so macOS can't check it for malware.
   - On macOS Sequoia (15) and later, Control-clicking the app and choosing Open no longer gets
     past this. (Source:
     [Apple, Updates to runtime protection in macOS Sequoia](https://developer.apple.com/news/?id=saqachfa).)
3. Open **System Settings > Privacy & Security** and scroll down to **Security**.
4. Click **Open Anyway**. The button is there for about an hour after you try to open the app.
5. Enter your login password and click **OK**.
6. If the warning appears again, click **Open**.

macOS then remembers your choice, and Job Radar opens normally from then on. (Sources:
[Apple, Open a Mac app from an unknown developer](https://support.apple.com/guide/mac-help/open-a-mac-app-from-an-unknown-developer-mh40616/mac)
and [Apple, Safely open apps on your Mac](https://support.apple.com/en-us/102445).)

**If you're comfortable with Terminal**, you can instead remove the "downloaded from the internet"
mark that macOS puts on the app:

```sh
xattr -dr com.apple.quarantine "/Applications/Job Radar.app"
```

To uninstall, drag Job Radar from Applications to the Trash.

## Linux

### AppImage

```sh
chmod +x JobRadar-X.Y.Z-linux-x64.AppImage
./JobRadar-X.Y.Z-linux-x64.AppImage
```

- You can also mark it as executable in your file manager (Properties > Permissions) and
  double-click it.
- If it says FUSE is missing, run it with `--appimage-extract-and-run` added at the end.

To remove it, delete the file.

### tar.gz

```sh
tar -xzf JobRadar-X.Y.Z-linux-x64.tar.gz
./JobRadar-X.Y.Z-linux-x64/JobRadar.App
```

To remove it, delete the folder.

### What your system needs

- **A recent C library (glibc 2.34 or later).** For example: Ubuntu 22.04, Debian 12, Fedora 35,
  RHEL 9, or anything newer.
- **The ICU library** for languages and regions. Most desktops already have it. If Job Radar
  doesn't start, install it: the `libicu` package on Fedora and RHEL, `libicu74` or similar on
  Ubuntu and Debian (`apt search libicu` shows the name).

## Where Job Radar keeps your data

| System | Folder |
|---|---|
| Windows | `%LOCALAPPDATA%\JobRadar` |
| macOS | `~/Library/Application Support/JobRadar` |
| Linux | `~/.local/share/jobradar` (or `$XDG_DATA_HOME/jobradar` if you've set it) |

Uninstalling keeps your data unless you choose otherwise:
- **Windows:** the uninstaller asks whether to delete it too. The default is to keep it.
- **macOS and Linux:** delete the folder yourself if you want it gone.

## Checking a download

Each release includes `SHA256SUMS`, a list of its files' SHA-256 checksums. Download it into the
same folder as your file, then check the file.

**Linux** (checks every listed file that's present):

```sh
sha256sum -c --ignore-missing SHA256SUMS
```

**macOS** (put your file's name in both places):

```sh
grep ' JobRadar-X.Y.Z-osx-arm64.dmg$' SHA256SUMS | shasum -a 256 -c
```

**Windows** (PowerShell, in the download folder):

```powershell
$file = "JobRadar-X.Y.Z-win-x64-setup.exe"
$expected = ((Select-String -Path SHA256SUMS -SimpleMatch "  $file").Line -split ' ')[0]
if ((Get-FileHash $file -Algorithm SHA256).Hash -eq $expected) { "OK" } else { "MISMATCH" }
```

"OK" means the file is the one the release built. "FAILED" or "MISMATCH" means it isn't, so
delete it and download it again.

### Build attestations

Every release file also has a signed attestation from GitHub. It shows which repository and
workflow built the file, and from which commit. With the [GitHub CLI](https://cli.github.com/)
installed:

```sh
gh attestation verify JobRadar-X.Y.Z-linux-x64.AppImage -R it-works-on-my-llm/job-radar
```

A successful check means the file was built by this repository's release workflow. It doesn't
mean the code is free of bugs: attestations aren't a guarantee that software is safe. (Sources:
[gh attestation verify](https://cli.github.com/manual/gh_attestation_verify) and
[GitHub, artifact attestations](https://docs.github.com/en/actions/concepts/security/artifact-attestations).)
