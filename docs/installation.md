# Install, upgrade and remove

RepoLark's program files are kept apart from [your data](data-and-recovery.md) and your repositories. No package
reads, moves or deletes either of those. Git is not included, so install Git 2.25 or later separately.

No package is signed by a developer yet. Compare a download with its `.sha256` file before you run it.

| | Program files | Your data |
| --- | --- | --- |
| Windows installer | `%LOCALAPPDATA%\Programs\RepoLark` | `%LOCALAPPDATA%\RepoLark` |
| Windows ZIP | Where you extract it | `%LOCALAPPDATA%\RepoLark` |
| macOS | `RepoLark.app`, usually in Applications | `~/Library/Application Support/RepoLark` |
| Debian package | `/usr` | `$XDG_DATA_HOME/RepoLark` or `~/.local/share/RepoLark` |
| Linux tar.gz | Where you extract it | The same as the Debian package |

Close RepoLark before an upgrade. An older version cannot open data that a newer one has changed: see
[upgrades](data-and-recovery.md#upgrades) for what happens to the data and how to go back.

## Windows

**Install.** Run `RepoLark-<version>-win-x64-setup.exe`, or `win-arm64` on an Arm computer. It installs for you only and needs no administrator. RepoLark is
then in the Start menu and in **Settings > Apps > Installed apps**. A desktop shortcut is optional.

The installer is unsigned, so Microsoft Defender SmartScreen can say that it protected your PC. If the checksum is right,
select **More info > Run anyway**. A computer managed by an organization may not allow it.

**Upgrade.** Run the newer installer. It replaces the program files, removes those the new version no longer has, and
keeps your choice of a desktop shortcut. While RepoLark is open it asks you to close it, and never closes it
itself. It does not install an older version over a newer one.

**If it was interrupted,** run the installer again. Until then RepoLark may not start. Your data is not involved.

**Remove.** Use **Installed apps**. To remove your data too, delete `%LOCALAPPDATA%\RepoLark` afterwards.

**Without anyone present.** `/VERYSILENT /SUPPRESSMSGBOXES` installs with no window, and `/TASKS=desktopicon` adds the desktop
shortcut. When RepoLark is open or newer, the installer changes nothing and ends with exit code 7.

**ZIP.** Extract it to a new folder for each version, and delete the old folder. Extracting over an old version can leave files
that do not belong. The ZIP and the installer hold the same program and use the same data.

## macOS

**Install.** Open the DMG for your processor and drag RepoLark to Applications. The app is not notarized, so macOS blocks
the first launch. Open **System Settings > Privacy & Security** and select **Open Anyway**.

**Upgrade.** Quit RepoLark, drag the new one to Applications and choose **Replace**. That replaces the whole app, so no old files
stay. macOS can ask you to allow it again. If the copy was interrupted, do it again.

**Remove.** Quit RepoLark and move it from Applications to the Bin.

## Ubuntu 24.04 or Debian 13

**Install or upgrade.** Close RepoLark and run `sudo apt install ./RepoLark-<version>-linux-x64.deb`, or `linux-arm64` on Arm. The package manager does not
notice an open RepoLark, which can fail until you restart it.

**If it was interrupted,** run the same command again.

**Remove.** Run `sudo apt remove repolark`. The package has no scripts and nothing outside `/usr`.

**tar.gz.** Extract it to a new folder for each version, as with the ZIP.

## What was tested

| | How | With |
| --- | --- | --- |
| Debian package, installed with its dependencies by apt, started and removed | By hand in a clean Ubuntu 24.04 root with Xvfb | The versions below |
| Debian package: upgrade from an earlier build, a stopped upgrade, repair and removal | `build/test-packages.ps1` | Ubuntu 24.04, dpkg 1.22.6, Git 2.43.0 |
| Windows installer: the same, and refusing while the program is open | By hand under Wine 9.0. It cannot run RepoLark, so another program stood in for it | Inno Setup 6.7.1 |

Dependencies on Ubuntu 24.04: libc6 2.39, libgcc-s1 and libstdc++6 14, libicu74 74.2, libssl3t64 3.0.13, ca-certificates
20240203, libfontconfig1 2.15.0, libx11-6 1.8.7, libice6 1.0.10, libsm6 1.2.3, libxext6 1.3.4, libxrandr2 1.5.2, libxi6 1.8.1,
libxcursor1 1.2.1, xdg-utils 1.1.3.

CI installs the Debian package with apt and runs `build/test-packages.ps1` on Windows and Ubuntu, x64 and Arm64, for each change to the code, and its log is the record for Windows.
Debian 13 and the macOS steps have no such record yet. [Desktop preview qualification](desktop-preview.md) lists
what still needs a person at a real desktop.
