#!/bin/sh
# Сборка Filmorez.exe компилятором mono (mcs). На Windows: build.bat
set -e
cd "$(dirname "$0")"
mkdir -p bin
mcs -optimize+ -target:winexe -out:bin/Filmorez.exe -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.IO.Compression.dll -r:System.IO.Compression.FileSystem.dll src/*.cs
cp -r fonts data bin/ ; mkdir -p bin/banners
echo "OK: bin/Filmorez.exe"
