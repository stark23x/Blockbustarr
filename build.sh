#!/bin/bash
# Builds Blockbustarr.exe (self-contained, single file) after running the tests.
# The installer is built on Windows by build-installer.cmd (WiX v5 only runs on Windows).
# Linux: needs Microsoft's .NET 10 SDK (dotnet-install.sh --channel 10.0).
# usage: ./build.sh 1.10.0
set -e
VER=${1:-1.0.0}
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
rm -rf out && mkdir -p out
dotnet build tests/Mediarr.Tests -c Release -v q
dotnet tests/Mediarr.Tests/bin/Release/net10.0/Mediarr.Tests.dll
dotnet publish src/Mediarr/Mediarr.csproj -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=none -p:GenerateDocumentationFile=false -p:Version=$VER -o out/publish
echo "$VER" > version.txt
ls -la out/publish/Blockbustarr.exe
