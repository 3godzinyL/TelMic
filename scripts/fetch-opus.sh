#!/usr/bin/env bash
# Pobiera libopus 1.6.1 (stabilna, styczeń 2026) i rozpakowuje do projektu Android.
# Uruchom przed pierwszym budowaniem aplikacji Android.
set -euo pipefail

OPUS_VERSION="1.6.1"
OPUS_URL="https://downloads.xiph.org/releases/opus/opus-${OPUS_VERSION}.tar.gz"
DEST="$(cd "$(dirname "$0")/.." && pwd)/android-app/app/src/main/cpp/opus"

if [ -f "$DEST/configure" ]; then
    echo "libopus już pobrany: $DEST"
    exit 0
fi

mkdir -p "$(dirname "$DEST")"
TMP="$(mktemp -d)"
echo "Pobieram libopus ${OPUS_VERSION}…"
curl -fL "$OPUS_URL" -o "$TMP/opus.tar.gz"
tar -xzf "$TMP/opus.tar.gz" -C "$TMP"
rm -rf "$DEST"
mv "$TMP/opus-${OPUS_VERSION}" "$DEST"
rm -rf "$TMP"
echo "Gotowe: $DEST"
