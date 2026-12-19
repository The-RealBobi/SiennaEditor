# Sienna Editor

Sienna Editor edits Level-5 CFG and BIN documents. It supports text search and replacement, batch export, conflict merging, packing and extracting batchCFG files with OneForAll and preview your text with several of the supported games' textboxes.

## Building

Use the .NET 10 SDK and check out the pinned public dependencies listed in the [build workflow](.github/workflows/dotnet-desktop.yml) under `dependency/CFGBINManager` and `dependency/VictoryTool`. Run `bash build.sh osx-arm64` for macOS or `./build.ps1 -Runtime win-x64` for Windows.

## License

[GNU General Public License v3.0](LICENSE) and [third-party notices](licenses/README.md).
