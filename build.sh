#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
[[ $# -eq 1 ]] || { echo "Usage: $0 RID (osx-arm64, osx-x64, win-x64 or linux-x64)" >&2; exit 2; }
rid="$1"
case "$rid" in osx-arm64|osx-x64|win-x64|win-arm64|linux-x64|linux-arm64) ;; *) echo "Unsupported runtime: $rid" >&2; exit 2 ;; esac
version="$(sed -nE 's/.*<VersionPrefix>([^<]+)<\/VersionPrefix>.*/\1/p' "$root/Directory.Build.props")"
mkdir -p "$root/dist"
output="$(mktemp -d "$root/dist/.build-$rid.XXXXXXXX")"
trap 'rm -rf -- "$output"' EXIT
dotnet publish "$root/src/SiennaEditor/SiennaEditor.csproj" -c Release -r "$rid" --self-contained true -o "$output" \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true \
  -p:TargetFrameworks=net10.0 -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false
archive="$root/dist/Sienna Editor-$version-$rid.zip"
if [[ "$rid" == osx-* ]]; then
  bundle_id="com.bobi.siennaeditor"
  bundle="$output/Sienna Editor.app"
  mkdir -p "$bundle/Contents/MacOS" "$bundle/Contents/Resources/data"
  cp -R "$output/data/." "$bundle/Contents/Resources/data/"
  cp -R "$output/licenses" "$bundle/Contents/Resources/"
  mkdir -p "$bundle/Contents/Resources/lib"
  cp "$output/CriFsV2Lib.dll" "$output/CriFsV2Lib.Definitions.dll" "$bundle/Contents/Resources/lib/"
  cp "$output/LICENSE" "$output/LICENSE-MATERIAL-DESIGN-ICONS.txt" "$bundle/Contents/Resources/"
  cp "$root/src/SiennaEditor/Assets/app.icns" "$bundle/Contents/Resources/app.icns"
  mv "$output/Sienna Editor" "$bundle/Contents/MacOS/Sienna Editor"
  cat > "$bundle/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleName</key><string>Sienna Editor</string>
<key>CFBundleDisplayName</key><string>Sienna Editor</string>
<key>CFBundleExecutable</key><string>Sienna Editor</string>
<key>CFBundleIdentifier</key><string>$bundle_id</string>
<key>CFBundleIconFile</key><string>app.icns</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleShortVersionString</key><string>$version</string>
<key>CFBundleVersion</key><string>$version</string>
<key>CFBundleDocumentTypes</key>
<array><dict>
  <key>CFBundleTypeName</key><string>Level-5 CFG or BIN document</string>
  <key>CFBundleTypeRole</key><string>Editor</string>
  <key>LSHandlerRank</key><string>Alternate</string>
  <key>LSItemContentTypes</key><array><string>$bundle_id.document</string></array>
</dict><dict>
  <key>CFBundleTypeName</key><string>Sienna Editor batchCFG</string>
  <key>CFBundleTypeRole</key><string>Editor</string>
  <key>LSHandlerRank</key><string>Alternate</string>
  <key>LSItemContentTypes</key><array><string>$bundle_id.batchcfg</string></array>
</dict></array>
<key>UTImportedTypeDeclarations</key>
<array><dict>
  <key>UTTypeIdentifier</key><string>$bundle_id.document</string>
  <key>UTTypeDescription</key><string>Level-5 CFG or BIN document</string>
  <key>UTTypeConformsTo</key><array><string>public.data</string></array>
  <key>UTTypeTagSpecification</key><dict>
    <key>public.filename-extension</key>
    <array><string>cfg</string><string>bin</string><string>cfgbin</string><string>objbin</string><string>clobin</string><string>fxbin</string><string>fxbiny</string><string>mevbin</string></array>
  </dict>
</dict><dict>
  <key>UTTypeIdentifier</key><string>$bundle_id.batchcfg</string>
  <key>UTTypeDescription</key><string>Sienna Editor batchCFG</string>
  <key>UTTypeConformsTo</key><array><string>public.data</string></array>
  <key>UTTypeTagSpecification</key><dict>
    <key>public.filename-extension</key><array><string>batchcfg</string></array>
  </dict>
</dict></array>
</dict></plist>
EOF
  chmod +x "$bundle/Contents/MacOS/Sienna Editor"
  if [[ "$(uname -s)" == Darwin ]]; then
    codesign --force --sign - "$bundle"
    codesign --verify --strict "$bundle"
  fi
  rm -f "$archive"
  (cd "$output" && zip -q -r "$archive" "Sienna Editor.app")
else
  executable="Sienna Editor"
  [[ "$rid" == win-* ]] && executable="$executable.exe"
  rm -f "$archive"
  (cd "$output" && zip -q -r "$archive" "$executable" data LICENSE LICENSE-MATERIAL-DESIGN-ICONS.txt licenses CriFsV2Lib.dll CriFsV2Lib.Definitions.dll)
fi
echo "Created $archive"
