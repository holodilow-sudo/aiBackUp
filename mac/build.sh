#!/bin/bash
set -euo pipefail
export ARCH="$(uname -m)"
export PYTHONPATH="$(pwd)/client/Discovery:$(pwd)/mac"
export MACOSX_DEPLOYMENT_TARGET=12.0
APP="dist/Ai BackUp.app"
BUNDLE_ID="io.github.holodilow-sudo.aibackup"
mkdir -p build/Ai.iconset
python - <<'PY'
from main import QApplication,icon
app=QApplication([])
art=icon()
for n in (16,32,128,256,512):
    for k in (1,2):
        size=n*k
        assert art.pixmap(64,64).scaled(size,size).save(f"build/Ai.iconset/icon_{n}x{n}"+('@2x' if k==2 else '')+'.png')
PY
iconutil -c icns build/Ai.iconset -o build/Ai.icns
python -m PyInstaller --noconfirm --clean --windowed --name 'Ai BackUp' --target-arch "$ARCH" \
    --icon build/Ai.icns --paths client/Discovery --hidden-import zstandard \
    --add-data 'client/Discovery/history-template.sql:.' --add-data 'client/TransferGuide.json:.' \
    --osx-bundle-identifier "$BUNDLE_ID" mac/main.py
python - <<'PY'
import plistlib
from pathlib import Path
file=Path('dist/Ai BackUp.app/Contents/Info.plist')
info=plistlib.loads(file.read_bytes())
info.update(CFBundleShortVersionString='7.1.16',CFBundleVersion='711601',LSMinimumSystemVersion='12.0',
    NSAppleEventsUsageDescription='Завершать Codex перед копированием по расписанию с вашего разрешения.',
    NSDocumentsFolderUsageDescription='Читать выбранные проекты и возвращать их файлы.',
    NSDownloadsFolderUsageDescription='Читать выбранные вложения и сохранять обновления.')
file.write_bytes(plistlib.dumps(info))
PY
codesign --force --deep --sign - "$APP"
codesign --verify --deep --strict --verbose=2 "$APP"
test "$(lipo -archs "$APP/Contents/MacOS/Ai BackUp")" = "$ARCH"
zipfile="AiBackUp-Mac-$ARCH.zip"
ditto -c -k --sequesterRsrc --keepParent "$APP" "$zipfile"
target="$(mktemp -d)"
ditto -x -k "$zipfile" "$target"
codesign --verify --deep --strict "$target/Ai BackUp.app"
mkdir -p "screens/$ARCH"
export AIB_TEST_SHOTS="$(pwd)/screens/$ARCH"
unset PYTHONPATH
cd "$target"
"./Ai BackUp.app/Contents/MacOS/Ai BackUp" --self-test
