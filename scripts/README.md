# Release scripts

Two helpers for shipping a new SoundBar version. Neither one commits, tags, pushes or creates the GitHub release: those steps stay manual.

Quick start: in a terminal at the repo root, type `./release`, then `./winget-submit` once the GitHub release is published. Those two root files (`release.cmd`, `winget-submit.cmd`) are personal shortcuts and are gitignored, so they stay on your PC; the `.cmd` files in this folder do the same thing and can be double-clicked.

## 1. `make-release.cmd`: build, zip and sign

1. Bump `CurrentVersion` in `src/SoundBar/Services/UpdateService.cs`.
2. Run `scripts\make-release.cmd` (double-click, or from a terminal with `-Version v4.6.0`, `-SkipBuild`, `-OutputDir <folder>`).

It publishes a self-contained win-x64 build with Visual Studio's MSBuild, zips it with `SoundBar.exe` at the root (leaving out `.pdb` debug files), signs the zip with `ReleaseTools/UpdateSigner`, then checks the signature against the public key in `UpdateService.cs`. The result goes to `Desktop\SoundBar-release-vX.Y.Z\`:

- `SoundBar-vX.Y.Z-windows-x64.zip`
- `SoundBar-vX.Y.Z-windows-x64.sig`

Upload both to the GitHub release tagged `vX.Y.Z`, with those exact names (the self-updater looks for them).

Needs: Visual Studio with the WinUI / Windows App SDK workload, the .NET 10 SDK, and `ReleaseTools/UpdateSigner/private.key` (never committed; the script stops if it's missing rather than let the signer make a new key).

## 2. `submit-winget.cmd`: send the release to winget

Run after the GitHub release is published. It first asks whether you've synced your `winget-pkgs` fork with `microsoft/winget-pkgs` (answer `y` to carry on), checks the release has the zip and sig, writes the updated `levon2805.SoundBar` manifest to `Desktop\SoundBar-winget-vX.Y.Z\` and shows it, and only submits after you say yes. `-NoSubmit` stops after writing the manifest.

Needs: `winget install Microsoft.WingetCreate`, then `wingetcreate token -s` once to sign in to GitHub.
