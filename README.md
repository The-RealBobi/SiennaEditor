# Sienna Editor

Sienna Editor edits Level-5 CFG and BIN documents. It supports text search and replacement, batch export, conflict merging, and packing and extracting batchCFG files with OneForAll.

## TextPreview

Open TextPreview from **Tools** to type a sample, or right-click a string field and select **Preview**. The **Chronicle Mode (Victory Road)** profile uses your own PC game resources. Set the folder for **INAZUMA ELEVEN Victory Road** under **Settings → Dumps**. You can point it at a Steam installation or an extracted dump with the font maps, atlases and menu resources.

TextPreview shows where lines run off screen, plays the typing and background animations, and recognizes Japanese furigana written as `[base/reading]`. Set the preview frame rate and whether it stays above the app under **Settings → TextPreview**. Change the interface language under **Settings → General**.

## Building

Use the .NET 10 SDK and check out the pinned public dependencies listed in the [build workflow](.github/workflows/dotnet-desktop.yml) under `dependency/CFGBINManager` and `dependency/VictoryTool`. Run `bash build.sh osx-arm64` for macOS or `./build.ps1 -Runtime win-x64` for Windows.

## License

[GNU General Public License v3.0](LICENSE) and [third-party notices](licenses/README.md).
