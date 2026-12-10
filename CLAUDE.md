# Update Center

## Versioning

You choose the version for every change, so the owner never has to. Do it in the same branch as the change, before committing.

1. Decide whether the change ships in the app. It does if it touches `src/` (code, `wwwroot`, `Assets`) or changes what the installed app shows or does. A change to only the README, `docs/`, tests, `.claude/` or scripts that the app does not run is not released: leave the version and `CHANGELOG.md` alone.
2. Pick the bump from the most significant change in the branch:
   - Major: an older saved file stops loading (`settings.json`, `history.json`, the package-list export), or a documented workflow, URL or command stops working.
   - Minor: something new the user can do or see (a source, a view, an action, a setting).
   - Patch: a fix, a visual or wording change, or a performance improvement.
3. Start from the newest version in `CHANGELOG.md` on `main`. If `main` has entries under `## [Unreleased]`, release them with this change and count them when choosing the bump.
4. Write the new `## [x.y.z] - YYYY-MM-DD` section at the top of `CHANGELOG.md` (today's date), under `### Added`, `### Changed`, `### Removed` or `### Fixed`. Write each entry as a user would read it in Settings → About. Never leave entries under `[Unreleased]`.
5. Set `<Version>` in `src/UpdateCenter/UpdateCenter.csproj` to the same number. `Project_version_matches_the_newest_changelog_release` fails if they differ.
6. Put the version in the PR description, with a one-line reason for the bump.
7. If `main` moves to the same or a higher version before the merge, rebase and take the next number.

After the owner says a PR is merged, tag the merge commit on `main` as `vx.y.z` and push the tag. The tag publishes the masked history to the public repository and builds the release there (README → Versions and release notes). Keep personal details out of new test samples: use `me` for the Windows user name.
