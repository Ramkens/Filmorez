@echo off
rem Сборка Filmorez.exe встроенным компилятором .NET Framework (ничего ставить не нужно)
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist bin mkdir bin
"%CSC%" /nologo /optimize+ /target:winexe /out:bin\Filmorez.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll src\*.cs
if errorlevel 1 exit /b 1
xcopy /e /i /y fonts bin\fonts >nul
xcopy /e /i /y data bin\data >nul
if not exist bin\banners mkdir bin\banners
echo OK: bin\Filmorez.exe
