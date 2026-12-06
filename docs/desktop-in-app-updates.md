# Desktop in-app updates

The Windows desktop portable package checks the latest public GitHub Release at startup and from **More → Check for updates**. It downloads to a temporary work directory, verifies the exact asset size and GitHub SHA-256 digest, checks the executable version, then asks before restarting. The helper applies only allowlisted program files; the `data`, `config`, and `web` directories are not included in a delta and are left in place.

For a delta asset named `DIP3-Desktop-delta-vA-to-vB-x64.zip`, include `DIP3-delta-manifest.json` with SHA-256 hashes for every program file in the base portable package. Include only changed or new program files beside the manifest. The updater verifies every manifest entry against the installed files before staging. A mismatch or invalid delta offers the full package when that asset is present.

Create the delta from two extracted portable desktop folders:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools/pack-desktop-delta.ps1 `
  -Base <old-portable-folder> -Target <new-portable-folder> `
  -FromVersion 1.5.1 -ToVersion 1.5.2 `
  -Output <release-folder>/DIP3-Desktop-delta-v1.5.1-to-v1.5.2-x64.zip
```

Keep the matching full portable package in the same Release as a recovery option. The updater chooses the smaller verified asset available for the installed version. Web portable packages continue to use their existing launcher and are not self-updated by the desktop updater.
