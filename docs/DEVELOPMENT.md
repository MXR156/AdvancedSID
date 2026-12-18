# Development

## Building

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows.

```powershell
.\build.ps1                          # runs the unit tests, then builds publish\AdvancedSID.exe
.\build.ps1 -SkipTests               # build only
.\build.ps1 -Package                 # also creates dist\AdvancedSID-<version>-win-x64.zip + .sha256
.\build.ps1 -Package -Version 1.2.3  # stamp a specific version (default: <Version> in the .csproj)
```

The output is a single self-contained EXE (~50 MB) that runs without .NET installed.
`publish\`, `dist\`, `bin\` and `obj\` are ignored by Git, so build output is never committed.

If PowerShell blocks the script, run it once with
`powershell -ExecutionPolicy Bypass -File .\build.ps1`.

## Project layout

```
src/AdvancedSID.Core     scanning, lock-file parsing, AD lookup, CSV export (no UI)
src/AdvancedSID          WinForms app (MainForm, LocationsDialog)
tests/                   unit tests (xUnit)
tools/                   test data generator
.github/workflows        CI build and release publishing
```

## Releases

The **Build** workflow compiles and tests every push and pull request. CI runs upload
nothing, so they use no GitHub Actions storage. To get an EXE for testing, build it locally
with `.\build.ps1`.

GitHub Releases is the only place the EXE is published. The workflow builds, tests and
attaches `AdvancedSID.exe` to a release (in about 3 minutes) only when:

- a release is published on the website (*Releases > Draft a new release*, create a tag such as `v0.2.0`), or
- a tag is pushed: `git tag v0.2.0` then `git push origin v0.2.0`, or
- it is run by hand: *Actions > Build > Run workflow*, entering the tag of an existing
  release (use this if a release is missing its EXE).

Tags must look like `v1.2.3` or `1.2.3` (a suffix such as `v1.2.3-beta.1` is allowed).
The EXE is stamped with the version from the tag. Before tagging, update `<Version>` in
`src/AdvancedSID/AdvancedSID.csproj` to match. The workflow warns if they differ. The
version is shown in the window title and in the EXE's file properties.

## Test data

`tools/New-TestProfiles.ps1` creates a fake four-location FSLogix layout with dummy VHDX,
`.meta` and `.lock` files. It includes healthy, unlocked and mismatched lock patterns.

```powershell
.\tools\New-TestProfiles.ps1 -Root C:\FSLogixTest -IncludeCurrentUser
```

In *Configure locations*, tick *Office* and *Cloud Cache* and use
`C:\FSLogixTest\Profiles1`, `Office1`, `Profiles2` and `Office2`.
`-IncludeCurrentUser` adds a folder with your own SID so an AD lookup succeeds; the other
SIDs are made up and show as *Orphaned* on a domain PC.

## Notes

- Lock files are UTF-16 text with a binary header; the session host name is pulled out with
  a host-name pattern (see `LockFileParser`).
- Only the top level of each user folder is examined, which is where FSLogix keeps the VHDX, lock and meta files.
- SIDs are resolved with the Windows LSA (works across trusts), then LDAP / the global
  catalog for display name, enabled state and last logon.
- Without Cloud Cache there are no `.lock` files. `DiskProbe` opens each VHD(X) for reading
  while denying other writers (FileShare.Read), and closes it at once. A sharing violation means a session host
  has it attached. `SessionHosts` lists the sessions on each configured host (one WTS call per
  host, offline hosts are skipped after a 2-second TCP check) and matches them to users by
  folder name or sAMAccountName.
