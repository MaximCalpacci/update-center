<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/banner-dark.png">
  <img alt="Update Center" src="docs/images/banner-light.png">
</picture>

# Update Center

A local web page that lists what's installed through winget, the Microsoft Store, npm and pnpm (global), pipx, uv tools, dotnet global tools and PowerShell modules, with the installed and latest version of each. You can update one package or all of them, or delete a package.

## What the page shows

- Each package's folder, with buttons to open it in Explorer or copy the path.
- A details panel (click a row): size on disk, whether it is on PATH, the commands it provides, description, license, homepage and release notes, what it depends on, which installed packages depend on it, and which of its programs are running now.
- A warning before an update or delete when one of the package's programs is running.
- Pin and unpin for winget packages.
- History of every update, delete and pin made from the page, with the command output. It is kept in `%APPDATA%\UpdateCenter\history.json` (last 500 entries) and survives reinstalls.
- A background check for updates. The tab title and icon show how many updates are waiting.
- Ctrl+K opens a command palette; `/` jumps to search. Dark and light themes.

Some packages can't be deleted from the page because Update Center needs them: the .NET runtime it runs on, winget's App Installer, npm and pnpm, PowerShellGet and PackageManagement, and the winget packages for Node.js and uv (which the npm and uv sources need). Python is not protected because several versions are often installed side by side. The default Rust toolchain can't be deleted either.

A source whose program isn't installed (for example cargo on a PC without Rust) shows as "not installed" in the sidebar instead of an error.

"Used by" for winget needs `winget show` for every installed package. That index is built in the background after start-up, so the panel can say "still indexing" for the first minute.

## Settings

`appsettings.json`:

| Setting | Default | Meaning |
|---|---|---|
| `BackgroundCheck:IntervalHours` | `4` | How often to check for updates in the background. `0` turns it off. Allowed: 0, or 0.25 to 720. Any other value stops the app at start-up with an error. |

Choices made on the page are saved in `%APPDATA%\UpdateCenter\settings.json`, which survives reinstalls. The Settings view (sidebar, or "Open settings" in Ctrl+K) shows them, along with the background check interval and where the settings and history files are. A settings file that can't be read is renamed to `settings.json.corrupt` and the defaults are used.

## Install

1. Download `UpdateCenter-win-Setup.exe` from the [latest release](https://github.com/MaximCalpacci/update-center/releases/latest) and run it. There is no admin prompt, and .NET is included, so nothing else needs to be installed first.
2. Update Center installs to `%LOCALAPPDATA%\UpdateCenter`, adds Start menu and desktop shortcuts, and starts in the tray at every logon. Turn off Start with Windows in Settings → Update Center to stop that.
3. It opens in its own window. Closing the window keeps it running in the tray. Tray → Quit stops it.
4. It updates itself. It downloads a new version from GitHub Releases in the background, at start and at every background check. Then it shows a notification and a "Restart to update" button in the sidebar, the tray menu and Settings → About. A version that is downloaded but not yet restarted into is also used at the next start. Settings → Update Center can turn this off.
5. To uninstall, use Settings → Apps → Installed apps. Settings and history in `%APPDATA%\UpdateCenter` are kept.

Update Center needs Windows 10 (2004) or later. The window uses the WebView2 runtime, which comes with Windows 11 and current Windows 10. Without it, the page opens in the browser instead.

## Run from source

```
start.cmd
```

or `dotnet run --project src\UpdateCenter`. This needs the .NET 10 SDK.
- Only one copy runs at a time. Starting a second one brings up the window of the copy that is already running.
- Add `-- --no-browser` to start in the tray only, or `-- --browser` to use the browser instead of the window. The page is also served at http://127.0.0.1:5180.
- A copy run from source does not update itself.

## Tray icon and notifications

- A tray icon shows while the app runs, including when it starts hidden at logon. Its tooltip says how many updates are waiting, and the icon gets a red dot when there are any. Clicking it opens the window. The menu has Open Update Center, Check for updates, Notifications (on or off) and Quit, which stops the app.
- After each background check, a Windows notification lists the updates found since the last one, for example "3 updates available: yt-dlp, Git, Node.js". Each update is announced once, also across restarts. Clicking the notification opens the page. Check now on the page does not notify.
- Turn notifications off in Settings or in the tray menu. Add `-- --no-tray` to `dotnet run` to start without the tray icon, for example while developing.

## Where the versions come from

| Source | Installed | Latest | Update one | Update all |
|---|---|---|---|---|
| winget | `winget list --source winget` | `Available` column of the same list | `winget upgrade --id <id> --exact` | `winget upgrade --all` |
| npm | `npm ls -g --depth=0 --json` | `npm outdated -g --json` | `npm install -g <name>@latest` | each outdated package |
| pipx | `pipx list --json` | PyPI JSON API | `pipx upgrade <name>` | `pipx upgrade-all` |
| uv | `uv tool list` | `uv tool list --outdated` | `uv tool upgrade <name>` | `uv tool upgrade --all` |
| dotnet | `dotnet tool list -g --format json` | NuGet flat container API, highest stable version | `dotnet tool update -g <id>` | each outdated tool |
| Microsoft Store | `winget list --source msstore` | `Available` column of the same list | `winget upgrade --id <id> --exact --source msstore` | `winget upgrade --all --source msstore` |
| Rust toolchains | `rustup toolchain list -v` | `rustup check` | `rustup update <toolchain>` | `rustup update` |
| cargo | `cargo install --list` | crates.io API, `max_stable_version` (one request a second, cached for an hour) | `cargo install <name> --locked` | each outdated crate |
| pnpm | `pnpm ls -g --depth=0 --json` | `pnpm outdated -g --format json` | `pnpm add -g <name>@latest` | each outdated package |
| PowerShell | `Get-InstalledModule` | `Find-Module -Repository PSGallery`, one call for all modules | `Update-Module -Name <name> -Force` | each outdated module |

| Source | Folder | Delete | Details and dependencies |
|---|---|---|---|
| winget | `winget list --source winget --details` (`Installed Location`; some installers don't report one) | `winget uninstall --id <id> --exact` | `winget show --id <id> --exact` |
| npm | `npm root -g` + name | `npm uninstall -g <name>` | the package's `package.json` |
| pipx | venv folder from `pipx list --json` | `pipx uninstall <name>` | PyPI JSON API |
| uv | `uv tool list --show-paths` | `uv tool uninstall <name>` | PyPI JSON API |
| dotnet | `%USERPROFILE%\.dotnet\tools\.store\<id>` | `dotnet tool uninstall -g <id>` | the package's `.nuspec` on NuGet |
| Microsoft Store | as winget | `winget uninstall --id <id> --exact --source msstore` | `winget show --source msstore` |
| Rust toolchains | the toolchain folder from `rustup toolchain list -v` | `rustup toolchain uninstall <toolchain>` (not the default toolchain) | links to rust-lang.org |
| cargo | none (`.cargo\bin` is shared) | `cargo uninstall <name>` | crates.io: description, homepage or repository, license |
| pnpm | `path` from `pnpm ls` | `pnpm remove -g <name>` | the package's `package.json` |
| PowerShell | `InstalledLocation` | `Uninstall-Module -Name <name> -AllVersions -Force` | `Get-InstalledModule` (description, author, project link) |

The list is loaded once and kept in memory. Use Check now to check again. After a job finishes, the app lists that source again.

## Notes

- Updates run one at a time, and their output streams into the panel at the bottom of the page.
- The app runs without admin rights. Installers that need admin rights show their own UAC prompt.
- winget pins (`winget pin add <id> --version 3.*`) show a "pinned" badge. `winget upgrade --all` skips pinned packages.
- "Latest" means the newest version, even across major versions (for example dotnet-ef 9 -> 11, or Helm 3 -> 4). Pin a package in winget to keep it on a major version.
- The server listens on 127.0.0.1 only. It accepts only `localhost` and `127.0.0.1` as the host name. It accepts a POST only if the request has the `X-UpdateCenter: 1` header. Updates, deletes and pins must name a package from the current list. Install is the exception: it names a package that isn't installed yet, so the id must match that source's naming rules (for example npm `^(@scope/)?name$` in lowercase, winget `Publisher.Name` without spaces). Versions may use only letters, digits and `.+_-`. Ids and versions are passed as single arguments, so a package name can't add options or commands.

## Export and import

- Settings → Export package list (or Ctrl+K) downloads `update-center-packages-<date>.json` (format `update-center/1`). It holds each package's source, id, name, version, pin and automatic-update choice. It has no folders or PC name, and leaves out sources that failed to load.
- Import… reads such a file and shows every entry as not installed here, installed (same or another version), source not available on this PC, or not a valid id. Missing packages are selected. Options: install the exact versions from the file (default: latest), pin winget packages that were pinned, and turn on automatic updates where the file has them. Installed packages are never changed.
- The import runs one job per source, like Update all, so one source failing doesn't stop the others. A file may hold at most 2,000 packages.

## Install new packages

Install (top right, or "Install a package…" in Ctrl+K) searches winget, the Microsoft Store, npm, pnpm, .NET tools, cargo and Rust toolchains, all at once, with chips to choose sources. pipx and uv find only an exact PyPI name, because PyPI has no search API. Packages that are already installed show a pill instead of the Install button. The install runs as a job like an update, and the list refreshes afterwards.

## Automatic updates

- Turn on "Update automatically" in a package's panel. After each background check, Update Center updates those packages by itself, one job at a time, recorded in History with an "auto" pill. Settings lists them and removes them.
- A package is skipped while one of its programs is running, and tried again at the next check. Pinned packages and packages Update Center depends on can't be turned on.
- When the batch finishes, one notification names what was updated and what failed. A separate one appears when an update needs a restart to finish. Updates done automatically are left out of the "updates available" notification.

## Tools and PATH

The "Tools and PATH" view (sidebar, or Ctrl+K) has two parts.

**Unmanaged tools.** Every program on PATH (by `PATHEXT`) is sorted into one of three groups:
- Managed: it sits in a package's folder or is one of a package's commands. These are not shown.
- Installed by its own installer: it sits under Program Files, `%LOCALAPPDATA%\Programs`, or a folder named by an Uninstall registry entry (install location, icon or uninstaller). pip's `Scripts` folders and `.cargo\bin` are attributed to pip and to rustup and cargo.
- Unmanaged: everything else, usually copied by hand or installed by a script. Each one is looked up in winget (`winget search --command`, then `--name`, exact matches only, cached for 6 hours).

Folders under Windows, `WindowsApps`, and winget's `Links` and `Packages` are skipped. For an unmanaged tool with a winget match, Install with winget installs the package. The install dialog can move the old copy to the Recycle Bin as soon as the install succeeds; otherwise, once the package is installed, Move old copy to Recycle Bin does it. Either way the move is recorded in History. When winget's version is older than the copy's own version (for a tool that updates itself), the row says "winget is older", and the dialog warns and leaves the old copy in place by default. That is refused under Program Files or Windows, for a file in a package's folder, for a running file, and when no other copy of the command is on PATH (app aliases in `WindowsApps` don't count). Ignore hides a tool by file name, for example `claude.exe`, which updates itself. Settings keeps the list.

**PATH health.** The raw User and Machine values are read from the registry, in search order (Machine first). It flags:
- missing folders
- duplicates in the same scope, compared after expanding `%VAR%`, ignoring case and a trailing `\`
- User entries that are also in Machine
- empty or quoted entries
- folders whose commands are hidden by an earlier folder (information only)

Missing, duplicate and empty entries are preselected. Remove selected first saves the current value to `%APPDATA%\UpdateCenter\path-backups\<scope>-<date>.txt`. It then writes the new value with its original type, so `%VAR%` entries keep working, and tells Windows the environment changed. Changing the Machine PATH asks for administrator rights. Restore a backup puts an earlier value back, after saving the current one. A change is refused if the PATH changed after the page loaded it.

## Restart needed

- When an installer can't replace a file because it is in use, it asks Windows to replace it at the next restart (`PendingFileRenameOperations` in the registry). The update then reports success, but the old file stays until a restart. Update Center reads that list and marks the package "restart needed". The Restart filter shows only those packages, and the job output says how many files are waiting.
- The package's panel lists the waiting files. Finish now closes the gap without a restart: it moves each new file over the old one (or deletes it), under the package folder only. It needs administrator rights for folders under Program Files or Windows, and it is disabled while one of the package's programs is running.
- Finish now does not edit the registry list. Windows skips an entry whose source file no longer exists, so the restart does nothing more for those files.

## PowerShell modules

- Only modules installed with `Install-Module` are listed, not the ones that ship with Windows.
- Modules installed for all users need admin rights to update or delete.
- `Update-Module` installs the new version next to the old one. Delete removes all versions.

## Versions and release notes

The version is `<Version>` in `src/UpdateCenter/UpdateCenter.csproj` and follows [Semantic Versioning](https://semver.org/): a major version for changes that break a saved file or a workflow, a minor version for new features, a patch version for fixes. The release notes are `CHANGELOG.md`, which is built into the app. The sidebar shows the version, and Settings → About and Ctrl+K → Show release notes open the notes. After an upgrade, the app shows "What's new" once, with every release since the last one you saw. A first install shows only the current release.

Claude picks the version for each change and releases it in the same pull request, following the rules in `CLAUDE.md`. To release by hand:
1. Move the changes into a new `## [x.y.z] - YYYY-MM-DD` section at the top of `CHANGELOG.md`, under `### Added`, `### Changed`, `### Removed` or `### Fixed`.
2. Set `<Version>` to the same number. A test fails if they differ, or if the newest release has no date.
3. After the merge, tag the merge commit `vx.y.z` and push the tag.
4. Development happens in the private repository `update-center-internal`. The tag runs `.github/workflows/publish-public.yml` there, which rewrites the history with `publish-public/publish.sh` and pushes it to the public repository `update-center`:
   - It drops the paths in `publish-public/internal-paths.txt`, masks personal details with `publish-public/replacements.txt`, and changes commit emails with `publish-public/mailmap`.
   - It refuses to publish if anything still matches `publish-public/forbidden.txt`.
   - It pushes without force, so a rewrite that differs from the published history fails instead of replacing it. Changing a rule rewrites old commits, so the first push after it has to be forced by hand.
   - It needs the secret `PUBLIC_REPO_TOKEN`: a fine-grained token with Contents read and write on `update-center` only.
5. In the public repository, the tag runs the Release workflow (`.github/workflows/release.yml`). It checks that the tag matches `<Version>`, runs the tests and builds the installer with [Velopack](https://velopack.io). It then publishes a GitHub Release with the notes from `CHANGELOG.md`. Installed copies read that repository without a GitHub token and pick it up at their next check.

To check the rewrite before tagging, run `FILTER_REPO=<path to git-filter-repo> bash publish-public/publish.sh . <empty folder>` and read the result.

To try an update before publishing it, pack two versions into one folder with `vpk pack`. Then start the installed app with `UPDATECENTER_FEED` set to that folder, and it reads the folder instead of GitHub.

## Tests

```
dotnet test
```

The parser tests use real command output saved in `tests/UpdateCenter.Tests/Samples`.
