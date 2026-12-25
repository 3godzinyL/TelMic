#!/usr/bin/env bash
# Instaluje APK na telefonie przez adb. Użycie: ./scripts/install-apk.sh [ścieżka-do-apk]
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APK="${1:-$ROOT/dist/app-debug.apk}"
if [ ! -f "$APK" ]; then
  APK="$(ls "$ROOT"/dist/*.apk 2>/dev/null | head -1 || true)"
fi
if [ -z "${APK:-}" ] || [ ! -f "$APK" ]; then
  echo "Brak APK. Zbuduj najpierw: ./scripts/build-android.sh"
  exit 1
fi
ADB="${ADB:-adb}"
if ! command -v "$ADB" >/dev/null 2>&1; then
  echo "Nie znaleziono adb. Zainstaluj platform-tools Google albo ustaw ADB=/ścieżka/adb."
  exit 1
fi
echo "Podłączone urządzenia:"
"$ADB" devices
echo "Instaluję: $APK"
"$ADB" install -r "$APK"
echo "Gotowe. Otwórz TelMic na telefonie."
