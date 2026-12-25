#!/usr/bin/env bash
# TelMic — wszystkie testy automatyczne dostępne bez telefonu i Windows:
#   1) referencja protokołu (Python)        2) TelMic.Core (C#/.NET)
#   3) kompilacja sztucznego telefonu i aplikacji Windows (tylko kompilacja; WPF wymaga Windows do uruchomienia)
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"

echo "== 1) Referencja protokołu (Python) =="
cd "$ROOT/protocol/reference"
python3 -m pytest -q

echo "== 2) Testy integracyjne mock PC <-> FakePhone (jeśli jest dotnet) =="
if command -v dotnet >/dev/null 2>&1; then
  echo "== 3) TelMic.Core (dotnet test) =="
  dotnet test "$ROOT/windows-app/tests/TelMic.Core.Tests/TelMic.Core.Tests.csproj" --nologo
  echo "== 4) Kompilacja: FakePhone + TelMic.Windows =="
  dotnet build "$ROOT/windows-app/src/TelMic.FakePhone/TelMic.FakePhone.csproj" --nologo -v q
  dotnet build "$ROOT/windows-app/src/TelMic.Windows/TelMic.Windows.csproj" --nologo -v q
else
  echo "(pominięto — brak dotnet w PATH)"
fi
echo "WSZYSTKIE TESTY PRZESZŁY (te, które dało się uruchomić)."
