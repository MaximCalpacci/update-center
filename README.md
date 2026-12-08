# Update Center

A local web page that lists what's installed through winget, npm (global), pipx, uv tools and dotnet global tools, with the installed and latest version of each. You can update one package or all of them.

## Run

```
start.cmd
```

or `dotnet run --project src\UpdateCenter`. The page opens at http://127.0.0.1:5180. Add `-- --no-browser` to the `dotnet run` command to start it without opening a browser tab.

To keep it running without a terminal, run `.\install-autostart.ps1`. It publishes the app to `%LOCALAPPDATA%\UpdateCenter` and registers a scheduled task that starts it hidden at every logon. Run it again after changing the code. `.\install-autostart.ps1 -Uninstall` removes both.

## Where the versions come from

| Source | Installed | Latest | Update one | Update all |
|---|---|---|---|---|
| winget | `winget list --source winget` | `Available` column of the same list | `winget upgrade --id <id> --exact` | `winget upgrade --all` |
| npm | `npm ls -g --depth=0 --json` | `npm outdated -g --json` | `npm install -g <name>@latest` | each outdated package |
| pipx | `pipx list --json` | PyPI JSON API | `pipx upgrade <name>` | `pipx upgrade-all` |
| uv | `uv tool list` | `uv tool list --outdated` | `uv tool upgrade <name>` | `uv tool upgrade --all` |
| dotnet | `dotnet tool list -g --format json` | NuGet flat container API, highest stable version | `dotnet tool update -g <id>` | each outdated tool |

The list is loaded once and kept in memory. Use Refresh to check again. After an update finishes, the app lists that source again.

## Notes

- Updates run one at a time, and their output streams into the panel at the bottom of the page.
- The app runs without admin rights. Installers that need admin rights show their own UAC prompt.
- winget pins (`winget pin add <id> --version 3.*`) show a "pinned" badge. `winget upgrade --all` skips pinned packages.
- "Latest" means the newest version, even across major versions (for example dotnet-ef 9 -> 11, or Helm 3 -> 4). Pin a package in winget to keep it on a major version.
- The server listens on 127.0.0.1 only. It accepts only `localhost` and `127.0.0.1` as the host name. It accepts a POST only if the request has the `X-UpdateCenter: 1` header and names a package from the current list.

## Tests

```
dotnet test
```

The parser tests use real command output saved in `tests/UpdateCenter.Tests/Samples`.
