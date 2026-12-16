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

The `-Base` folder must be built from the released version tag (for example `git worktree add ../v1.5.2 v1.5.2` + `dotnet publish`), never from an intermediate or locally modified build: every manifest hash is compared against the files on the user's machine, so a delta cut against a different base fails preparation and the old client can only fall back to the full package (`v1.5.2` → `v1.5.3` was re-cut against tag `v1.5.2` for this reason).

Update source: the latest Release is read from Gitee first with GitHub as fallback. Gitee attachments are hosted domestically, but the Gitee Release API returns only `name` + `browser_download_url` (no size / digest), so the client verifies Gitee assets against `SHA256SUMS` in the repository root (`<sha256> <size> <file-name>` per line, read from `raw/master/SHA256SUMS`). GitHub assets keep using their built-in `sha256:` digest as a second source.

Publishing with the Gitee API (token in `tools/.gitee-token.local`, gitignored, or `GITEE_TOKEN`):

```powershell
python tools/gitee_release.py ensure v1.5.4 "医保智汇 v1.5.4" <notes-file>
python tools/gitee_release.py upload v1.5.4 dist/release/DIP3-Desktop-delta-v1.5.3-to-v1.5.4-x64.zip dist/release/DIP3-Desktop-v1.5.4-x64.zip
```

Rewrite `SHA256SUMS` and push to both remotes before/after uploading so clients can verify the new assets. When both sources carry the release, a client prefers the side with verifiable assets (Gitee first once its attachment + `SHA256SUMS` entry exist).
