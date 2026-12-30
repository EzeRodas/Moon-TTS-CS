#!/usr/bin/env bash
# Builds the self-contained libespeak-ng (.so on Linux, .dll on Windows/MSYS2, .dylib on macOS)
# and stages pruned espeak-ng-data for Kitten and Sano engine workers.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
WORK_DIR="$(mktemp -d -t moontts-espeak-build-XXXXXX)"
trap 'rm -rf "$WORK_DIR"' EXIT

UNAME_S="$(uname -s)"
UNAME_M="$(uname -m)"
IS_WINDOWS=0
IS_MACOS=0
case "$UNAME_S" in
    MINGW*|MSYS*|CYGWIN*) IS_WINDOWS=1 ;;
    Darwin*) IS_MACOS=1 ;;
esac
NPROC="$(nproc 2>/dev/null || sysctl -n hw.ncpu 2>/dev/null || echo 4)"

ESPEAK_VERSION="1.52.0"
ESPEAK_SHA256="bb4338102ff3b49a81423da8a1a158b420124b055b60fa76cfb4b18677130a23"
ESPEAK_URL="https://github.com/espeak-ng/espeak-ng/archive/refs/tags/${ESPEAK_VERSION}.tar.gz"

verify_sha256() {
    local file="$1"
    local expected="$2"
    local actual
    if command -v sha256sum >/dev/null 2>&1; then
        actual="$(sha256sum "$file" | awk '{print tolower($1)}')"
    elif command -v shasum >/dev/null 2>&1; then
        actual="$(shasum -a 256 "$file" | awk '{print tolower($1)}')"
    else
        echo "Error: neither sha256sum nor shasum is available to verify $file" >&2
        exit 1
    fi
    if [ "$actual" != "$expected" ]; then
        echo "Error: SHA-256 mismatch for $file (expected $expected, got $actual)" >&2
        exit 1
    fi
}

echo "[1/4] Downloading eSpeak NG ${ESPEAK_VERSION} source..."
curl -fsSL "$ESPEAK_URL" -o "$WORK_DIR/espeak-ng.tar.gz"
verify_sha256 "$WORK_DIR/espeak-ng.tar.gz" "$ESPEAK_SHA256"
tar -xzf "$WORK_DIR/espeak-ng.tar.gz" -C "$WORK_DIR"

ESPEAK_SRC="$WORK_DIR/espeak-ng-${ESPEAK_VERSION}"

echo "[2/4] Configuring and compiling libespeak-ng..."
python3 - \
    "$ESPEAK_SRC/src/include/espeak-ng/speak_lib.h" \
    "$ESPEAK_SRC/src/include/espeak-ng/espeak_ng.h" \
    "$ESPEAK_SRC/src/include/espeak/speak_lib.h" <<'PY'
import sys

for h_path in sys.argv[1:]:
    with open(h_path, encoding="utf-8") as f:
        h_text = f.read()
    h_text = h_text.replace("__declspec(dllimport)", "")
    with open(h_path, "w", encoding="utf-8") as f:
        f.write(h_text)
PY

cd "$ESPEAK_SRC"
./autogen.sh

EXTRA_CFLAGS="-O3 -fPIC -D_GNU_SOURCE"
EXTRA_LIBS="-lm"
SHARED_FLAGS=""
EXE_EXT=""
ESPEAK_DATA_DIR="$ESPEAK_SRC"
if [ "$IS_WINDOWS" -eq 1 ]; then
    EXTRA_CFLAGS="-O3 -D_GNU_SOURCE"
    EXTRA_LIBS="-lm -ladvapi32"
    SHARED_FLAGS="--disable-shared --enable-static"
    EXE_EXT=".exe"
    ESPEAK_DATA_DIR="$(cygpath -m "$ESPEAK_SRC" 2>/dev/null || echo "$ESPEAK_SRC")"
fi

./configure \
    --prefix="$WORK_DIR/install" \
    $SHARED_FLAGS \
    --without-async \
    --without-mbrola \
    --without-pcaudiolib \
    --without-sonic \
    --without-klatt \
    --without-speechplayer \
    CFLAGS="$EXTRA_CFLAGS" \
    LIBS="$EXTRA_LIBS" || { cat config.log; exit 1; }

make -j"$NPROC" src/libespeak-ng.la "src/espeak-ng${EXE_EXT}"
make -j"$NPROC" espeak-ng-data/phontab espeak-ng-data/en_dict

echo "[3/4] Compiling language dictionaries..."
LANGS="af ar pt fr zh hr cs da de et en es el fi he hu is id hi fa it ja ko la lt ms nl mi pl ro ru sv sw te tr"
for l in $LANGS; do
    (cd dictsource && ESPEAK_DATA_PATH="$ESPEAK_DATA_DIR" "../src/espeak-ng${EXE_EXT}" --compile="$l")
done

echo "[4/4] Staging native library and pruned espeak-ng-data into $SCRIPT_DIR..."
DATA_OUT="$SCRIPT_DIR/espeak-ng-data"
rm -rf "$DATA_OUT"
mkdir -p "$DATA_OUT"

if [ "$IS_WINDOWS" -eq 1 ]; then
    NATIVE_OUT="$SCRIPT_DIR/runtimes/win-x64/native"
    rm -rf "$NATIVE_OUT"
    mkdir -p "$NATIVE_OUT"
    ESPEAK_A=""
    if [ -f "$ESPEAK_SRC/src/.libs/libespeak-ng.a" ]; then
        ESPEAK_A="$ESPEAK_SRC/src/.libs/libespeak-ng.a"
    elif [ -f "$ESPEAK_SRC/src/libespeak-ng.a" ]; then
        ESPEAK_A="$ESPEAK_SRC/src/libespeak-ng.a"
    else
        echo "Error: libespeak-ng.a not found in $ESPEAK_SRC/src"
        exit 1
    fi
    gcc -shared -O3 \
        -o "$NATIVE_OUT/libespeak-ng.dll" \
        -Wl,--whole-archive "$ESPEAK_A" -Wl,--no-whole-archive \
        -Wl,--export-all-symbols \
        -static -static-libgcc \
        -lm -ladvapi32
    strip --strip-unneeded "$NATIVE_OUT/libespeak-ng.dll"
    NATIVE_LIB_PATH="$NATIVE_OUT/libespeak-ng.dll"
elif [ "$IS_MACOS" -eq 1 ]; then
    if [ "$UNAME_M" = "arm64" ]; then
        MAC_RID="osx-arm64"
    else
        MAC_RID="osx-x64"
    fi
    NATIVE_OUT="$SCRIPT_DIR/runtimes/${MAC_RID}/native"
    rm -rf "$NATIVE_OUT"
    mkdir -p "$NATIVE_OUT"
    DYLIB_PATH=""
    for f in "$ESPEAK_SRC"/src/.libs/libespeak-ng*.dylib; do
        if [ -f "$f" ]; then
            DYLIB_PATH="$f"
            break
        fi
    done
    if [ -z "$DYLIB_PATH" ]; then
        echo "Error: libespeak-ng dylib not found in $ESPEAK_SRC/src/.libs"
        exit 1
    fi
    cp -L "$DYLIB_PATH" "$NATIVE_OUT/libespeak-ng.dylib"
    strip -x "$NATIVE_OUT/libespeak-ng.dylib"
    NATIVE_LIB_PATH="$NATIVE_OUT/libespeak-ng.dylib"
else
    if [ "$UNAME_M" = "aarch64" ] || [ "$UNAME_M" = "arm64" ]; then
        LINUX_RID="linux-arm64"
    else
        LINUX_RID="linux-x64"
    fi
    NATIVE_OUT="$SCRIPT_DIR/runtimes/${LINUX_RID}/native"
    rm -rf "$NATIVE_OUT"
    mkdir -p "$NATIVE_OUT"
    cp -L "$ESPEAK_SRC/src/.libs/libespeak-ng.so" "$NATIVE_OUT/libespeak-ng.so"
    strip --strip-unneeded "$NATIVE_OUT/libespeak-ng.so"
    NATIVE_LIB_PATH="$NATIVE_OUT/libespeak-ng.so"
fi

for core_file in phontab phonindex phondata phondata-manifest intonations; do
    cp "$ESPEAK_SRC/espeak-ng-data/$core_file" "$DATA_OUT/"
done

cp "$ESPEAK_SRC/espeak-ng-data/"*_dict "$DATA_OUT/"
cp -r "$ESPEAK_SRC/espeak-ng-data/lang" "$DATA_OUT/"
cp "$ESPEAK_SRC/COPYING" "$DATA_OUT/LICENSE-espeak-ng.txt"

echo "Done! Native library: $(ls -lh "$NATIVE_LIB_PATH")"
echo "Data size: $(du -sh "$DATA_OUT")"
