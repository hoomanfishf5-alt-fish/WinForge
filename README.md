# WinForge

A Windows 10/11 setup and tweaking tool in C# and WinUI 3, based on the catalog and scripts of
[Chris Titus Tech's WinUtil](https://github.com/ChrisTitusTech/winutil) (snapshot `aae4578`, 21 December 2026).
Not affiliated with that project.

**Status:** the Windows build and engine tests pass in GitHub Actions. Nobody has launched the app or
tried its changes on a real PC yet.

## Get a build (no Visual Studio needed)

1. Open the **Actions** tab, then the latest successful `build` run.
2. Download the `WinForge-win-x64` artifact (you need to be signed in to GitHub).
3. Unzip it on a PC and run `WinForge.exe`.

Or locally, with the .NET 10 SDK: `dotnet publish src/WinForge.App -c Release -r win-x64 -p:Platform=x64`

Try it in a virtual machine or Windows Sandbox first. It needs administrator rights and changes system settings.

## What it adds to WinUtil

- Preview of registry, service and script changes before applying.
- A journal of previous values, so undo restores what you had rather than assumed defaults.
- Applied and partly applied badges, plus caution and "cannot be fully undone" labels.
- Restore point on by default; nothing is applied if it fails.
- A command line tool: `winforge-cli --preset Minimal` previews, `--apply` applies.

## Limits

- Script changes are reversed by WinUtil's undo script where one exists; they are not snapshotted.
- Apps install through WinGet only (no Chocolatey).
- WinUtil's Win11 ISO creator and O&O ShutUp10 launcher are not included.
- If you elevate with a different account, per-user (HKCU) settings apply to that account.

## Layout

`src/WinForge.Core` engine · `src/WinForge.App` WinUI 3 · `src/WinForge.Cli` · `tests/WinForge.Tests`
