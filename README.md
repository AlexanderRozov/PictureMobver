# PictureMobver

A dark, cross-platform desktop image sorter for large image folders, built with C# / .NET 10, Avalonia UI and SkiaSharp.

## MVP
- Windows, Linux and macOS desktop targets.
- Recursive source scan for PNG, JPG/JPEG, GIF and WebP.
- Add destination folders; each folder becomes a one-click sorting button.
- Configurable Move / Copy mode.
- Collision-safe naming; existing files are never overwritten.
- Previous / Skip navigation and one-step Undo.
- Preview decoding runs off the UI thread.
- Core file operations covered by xUnit tests.

GIF preview currently displays the codec-decoded frame; animated playback is a planned enhancement. Persistent settings, thumbnail cache, virtualized thumbnail grid, keyboard shortcuts and a durable multi-step undo journal are also planned.

## Requirements
.NET 10 SDK and the native AOT toolchain for the target operating system.

## Build and test
```sh
dotnet restore PictureMobver.sln
dotnet build PictureMobver.sln -c Release
dotnet run --project src/PictureMobver.App
dotnet test PictureMobver.sln -c Release
```

## Native AOT publish
Publish on each target OS:
```sh
dotnet publish src/PictureMobver.App -c Release -r win-x64
dotnet publish src/PictureMobver.App -c Release -r linux-x64
dotnet publish src/PictureMobver.App -c Release -r osx-arm64
```
For Intel macOS use `osx-x64`. AOT is a native compilation; build separately on each platform.

## Structure
- `PictureMobver.Core`: file discovery and sorting logic, independent of UI.
- `PictureMobver.App`: Avalonia UI and SkiaSharp image decoding.
- `tests/PictureMobver.Core.Tests`: file operation tests.
- `.github/workflows/build.yml`: Windows, Linux and macOS CI build/test matrix.

Review Avalonia, SkiaSharp and native dependency licenses before redistribution.
