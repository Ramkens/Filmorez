#!/bin/sh
# Сборка консольной версии компилятором mono (mcs) - для тестов на Linux. Окно есть только в сборке Windows: build.bat
set -e
cd "$(dirname "$0")"
mkdir -p bin
mcs -langversion:5 -define:NOUI -optimize+ -target:exe -out:bin/Filmorez.exe -r:System.IO.Compression.dll -r:System.IO.Compression.FileSystem.dll $(ls src/*.cs | grep -v -E "MainForm|Ui.cs")
cp -r fonts data bin/ ; mkdir -p bin/banners
echo "OK: bin/Filmorez.exe"
