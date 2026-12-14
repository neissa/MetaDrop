@echo off
rem Reconstruit MetaDrop.exe (un seul fichier, ExifTool embarque). Utilise le compilateur C# deja present dans Windows.
cd /d "%~dp0"
if not exist build mkdir build
if not exist build\exiftool.zip (
  echo Telechargement d'ExifTool...
  curl -L -o build\exiftool.zip "https://sourceforge.net/projects/exiftool/files/exiftool-13.68_64.zip/download" || exit /b 1
)
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:MetaDrop.exe ^
  /reference:System.Windows.Forms.dll,System.Drawing.dll,System.IO.Compression.dll,System.IO.Compression.FileSystem.dll ^
  /resource:build\exiftool.zip,exiftool.zip src\MetaDrop.cs
