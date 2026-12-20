# Changelog

All notable changes to Update Center. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/). The app shows these notes in Settings → About, and once after each upgrade.

## [2.2.1] - 2026-12-20

### Fixed
- Updating a winget package that needs administrator rights, such as Windows Subsystem for Linux, no longer just fails: Windows asks for permission and the update runs again as administrator.

## [2.2.0] - 2026-12-11

### Added
- Installing a tool with winget from the Tools page can move the old copy to the Recycle Bin once the install succeeds, so you no longer have to do it by hand.

### Changed
- The Tools page warns with "winget is older" when winget offers an older version than the copy you already have, such as a tool that updates itself.

### Fixed
- After you install a tool with winget, the Tools page shows it as installed right away instead of hours later.

## [2.1.1] - 2026-12-11

### Fixed
- The switches in Settings line up with each other, and their labels no longer wrap.

## [2.1.0] - 2026-12-10

### Added
- Settings has a "Start with Windows" switch. Turn it off and Update Center no longer starts in the tray when you sign in. Updates keep your choice.

### Changed
- "Update automatically" and "Start with Windows" have their own Update Center card in Settings, above About.

## [2.0.0] - 2026-12-10

### Added
- An installer, `UpdateCenter-win-Setup.exe`, on GitHub Releases. It needs no admin rights and no separate .NET install, adds Start menu and desktop shortcuts, and starts Update Center in the tray at every logon.
- Update Center updates itself. It downloads new versions in the background and then shows "Restart to update" in the sidebar, the tray menu and Settings → About. A downloaded version is also used at the next start. Settings → About can turn this off.
- Update Center opens in its own window instead of a browser tab. Closing the window keeps it in the tray, and a click on the tray icon brings it back. The window remembers its size and position.

### Changed
- Starting Update Center while it already runs brings up the open window instead of failing.
- A single click on the tray icon opens Update Center. It used to take a double-click.

### Removed
- `install-autostart.ps1`. Install Update Center with `UpdateCenter-win-Setup.exe` instead. To move from a version before 2.0.0, quit it from its tray icon, delete the `UpdateCenter` scheduled task and the `%LOCALAPPDATA%\UpdateCenter` folder, then run the installer.

## [1.2.0] - 2026-12-09

### Added
- A Legend button above the list, also in Ctrl K, that explains every status label and button.

### Fixed
- Pinned packages no longer show an Update button or count as updates in the sidebar, the Updates filter and Update all. Their newer version shows in grey, and their details say to unpin to update.

## [1.1.1] - 2026-12-09

### Fixed
- When winget lists a newer version but has no installer that fits how the app is installed, such as Epic Games Launcher installed for one user, the update now says so and suggests pinning, instead of "failed (exit code -1978335189)".

## [1.1.0] - 2026-12-09

### Added
- Update anyway in a package's details, for winget apps whose installed version is unknown.

### Fixed
- winget apps whose installer records no version now show "Unknown" instead of a waiting update. They no longer count toward the update badge, notifications or Update all, where winget skipped them anyway.

## [1.0.1] - 2026-12-09

### Changed
- New logo on the page, the tab icon and the app's .exe icon. The tray icon uses the same green tile, with a red dot when updates are waiting.

## [1.0.0] - 2026-12-09

### Added
- Microsoft Store, pnpm global packages, PowerShell modules, Rust toolchains (rustup) and cargo crates as sources.
- Search and install new packages from winget, the Microsoft Store, npm, pnpm, .NET tools, cargo and Rust toolchains. pipx and uv find exact PyPI names.
- Export the package list to a file and import it on another PC, with pins and automatic-update choices.
- Automatic updates for packages you choose, run by the background check.
- A tray icon and Windows notifications when new updates are found or a background update finishes.
- "Restart needed" on packages whose files Windows replaces at the next restart, and Finish now to replace them without one.
- A Tools view that finds programs on PATH no package manager owns, and a PATH health check that removes missing and duplicate folders, with a backup to restore.
- A Settings page, and release notes with the app version in the sidebar.
- The last package list shows at once after a restart while a fresh check runs.

### Changed
- The app needs Windows and the .NET 10 Desktop runtime, for the tray icon and notifications.

## [0.3.0] - 2026-12-08

### Added
- A spinner on each package while it updates.

### Fixed
- Each package's update result is read from the refreshed list.
- Open folder works when the package path ends in a backslash.

## [0.2.0] - 2026-12-08

### Added
- A dark dashboard design.
- A details panel with each package's folder, the programs that use it, and its history.
- Delete a package.

### Fixed
- The app keeps running when a registry request times out.
- Review findings on usage, protection and the details panel.

## [0.1.0] - 2026-12-08

### Added
- List and update winget, npm, pipx, uv and .NET global tools from a local web page.
