#!/usr/bin/env bash
# TelMic — budowanie aplikacji Android (Linux/macOS). Użycie: ./scripts/build-android.sh [--release]
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
APP="$ROOT/android-app"
cd "$APP"

# 1) libopus (źródła) — potrzebne do kompilacji natywnej
if [ ! -f "$APP/app/src/main/cpp/opus/configure" ]; then
  echo "Pobieram libopus…"
  "$ROOT/scripts/fetch-opus.sh"
fi

# 2) Wrapper Gradle (jeśli brak, a jest lokalny Gradle)
if [ ! -x "$APP/gradlew" ]; then
  if command -v gradle >/dev/null 2>&1; then
    echo "Generuję wrapper Gradle…"
    gradle wrapper --gradle-version 9.6.1 --distribution-type bin
  else
    echo "Brak ./gradlew i brak polecenia 'gradle' w PATH."
    echo "Zainstaluj Gradle 9.6.1 (https://gradle.org/install) albo Android Studio, a potem uruchom ponownie."
    exit 1
  fi
fi

# 3) Podpisywanie release (opcjonalne): plik app/signing.properties (patrz docs/README_PL.md)
TASK="assembleDebug"
if [ "${1:-}" = "--release" ]; then
  TASK="assembleRelease"
  if [ ! -f "$APP/app/signing.properties" ]; then
    echo "UWAGA: brak app/signing.properties — buduję NIEpodpisany release (instalacja na telefonie się nie uda)."
    echo "Aby podpisać: utwórz klucz (keytool) i plik signing.properties — instrukcja w docs/README_PL.md."
  fi
fi

echo "Buduję: $TASK"
./gradlew "$TASK"

APK_DIR="$APP/app/build/outputs/apk/${TASK/assemble/}"
APK_DIR="$(echo "$APK_DIR" | tr '[:upper:]' '[:lower:]')"
mkdir -p "$ROOT/dist"
cp "$APK_DIR"/*.apk "$ROOT/dist/" 2>/dev/null || true
echo "APK gotowy. Katalog: $ROOT/dist (instalacja: ./scripts/install-apk.sh)"
