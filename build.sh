#!/usr/bin/env bash
# Gera publish/Vitals.exe e installer/Vitals-Instalador-X.Y.Z.exe
# Requer: .NET SDK 10 e NSIS (makensis).
set -euo pipefail
cd "$(dirname "$0")"
VERSION=$(grep -oP '(?<=<Version>)[^<]+' src/Vitals/Vitals.csproj)
rm -rf publish
dotnet publish src/Vitals/Vitals.csproj -c Release -o publish
(cd installer && makensis -V2 -DVERSION="$VERSION" vitals.nsi)
echo "Pronto: installer/Vitals-Instalador-$VERSION.exe"
