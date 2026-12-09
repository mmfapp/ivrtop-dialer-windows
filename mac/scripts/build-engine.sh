#!/usr/bin/env bash
# build-engine.sh - build the IVRTOP SIP engine for macOS (universal arm64 + x86_64).
#
# Builds OpenSSL (static), Opus (static), webrtc-audio-processing (static, the echo canceller), libre and baresip
# (static), then mac/spike (the engine as a dylib +
# the ivr_spike test CLI, and the production static library), and packs IVRTOPSip.xcframework:
#   mac/build/dist/IVRTOPSip.xcframework       one static library + ivrtop_sip.h + module.modulemap (Swift: import IVRTOPSip)
#   mac/build/dist/IVRTOPSip.xcframework.zip
#   mac/build/dist/THIRD-PARTY-NOTICES.txt     the licences of everything above, from their sources (the app bundles it)
#
# Runs on a Mac with Xcode, CMake, Ninja, Meson, Perl and Git (Codemagic: codemagic.yaml, workflow macos-engine).
# Versions are pinned below. Everything goes into mac/build (git-ignored); mac/build/deps is safe to cache.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
B="$ROOT/mac/build"
SRC="$B/src"
DEPS="$B/deps"
DIST="$B/dist"

RE_TAG="v4.13.0"
BARESIP_TAG="v4.13.0"
OPENSSL_TAG="openssl-3.5.10"   # 3.5 LTS, Apache-2.0
OPUS_TAG="v1.5.2"
# PulseAudio's packaging of the WebRTC audio processing module (AEC3), BSD-3-Clause; abseil inside (Apache-2.0)
WAP_VERSION="1.3"
WAP_SHA256="2365e93e778d7b61b5d6e02d21c47d97222e9c7deff9e1d0838ad6ec2e86f1b9"

ARCHS="${ARCHS:-arm64 x86_64}"
CMAKE_ARCHS="$(echo "$ARCHS" | tr ' ' ';')"
export MACOSX_DEPLOYMENT_TARGET="${MACOSX_DEPLOYMENT_TARGET:-13.0}"
JOBS="${JOBS:-$(sysctl -n hw.ncpu)}"
MODULES="g711;opus;srtp;presence;coreaudio;stun;turn;ice;ausine;aufile;webrtc_aec"

log() { printf '\n==> %s\n' "$*"; }

clone() { # url tag dir
  if [ ! -d "$3/.git" ]; then
    git -c advice.detachedHead=false clone -q --depth 1 --branch "$2" "$1" "$3"
  fi
}

mkdir -p "$SRC" "$DEPS" "$DIST"

log "Sources"
clone https://github.com/openssl/openssl.git "$OPENSSL_TAG" "$SRC/openssl"
clone https://github.com/xiph/opus.git       "$OPUS_TAG"    "$SRC/opus"
clone https://github.com/baresip/re.git      "$RE_TAG"      "$B/re"
clone https://github.com/baresip/baresip.git "$BARESIP_TAG" "$B/baresip"

# Our libre patches (mac/patches/re-*.patch), applied once (a cached checkout may have them already).
# re-sipsub-auth.patch: a SUBSCRIBE whose credentials are rejected ends at once (no retry every minute, no
# un-SUBSCRIBE), and sipsub_ivr_forget() lets the engine drop a subscription silently (Fail2Ban).
for p in "$ROOT"/mac/patches/re-*.patch; do
  if git -C "$B/re" apply --reverse --check "$p" 2>/dev/null; then
    echo "libre patch already applied: $(basename "$p")"
  else
    git -C "$B/re" apply "$p"
    echo "libre patch applied: $(basename "$p")"
  fi
done
# Our baresip patches (mac/patches/baresip-*.patch), the same way.
# baresip-refer-ask.patch: a received REFER leaves the call established until the user chooses; the engine marks it
# as transferring only when it follows the REFER (call_ivr_set_transferring).
for p in "$ROOT"/mac/patches/baresip-*.patch; do
  if git -C "$B/baresip" apply --reverse --check "$p" 2>/dev/null; then
    echo "baresip patch already applied: $(basename "$p")"
  else
    git -C "$B/baresip" apply "$p"
    echo "baresip patch applied: $(basename "$p")"
  fi
done

# ---------------------------------------------------------------- OpenSSL (static, per arch, then lipo)
OSSL="$DEPS/openssl-$OPENSSL_TAG"
if [ ! -f "$OSSL/lib/libssl.a" ]; then
  log "OpenSSL $OPENSSL_TAG ($ARCHS)"
  libs_ssl=(); libs_crypto=()
  for arch in $ARCHS; do
    bdir="$B/obj/openssl-$arch"
    rm -rf "$bdir"; mkdir -p "$bdir"
    ( cd "$bdir" && "$SRC/openssl/Configure" "darwin64-$arch-cc" no-shared no-tests no-docs no-apps \
        --prefix="$DEPS/openssl-$arch" --openssldir="$DEPS/openssl-$arch/ssl" \
        "-mmacosx-version-min=$MACOSX_DEPLOYMENT_TARGET" >/dev/null \
      && make -j"$JOBS" >/dev/null && make install_sw >/dev/null )
    libs_ssl+=("$DEPS/openssl-$arch/lib/libssl.a")
    libs_crypto+=("$DEPS/openssl-$arch/lib/libcrypto.a")
  done
  mkdir -p "$OSSL/lib"
  rm -rf "$OSSL/include"; cp -R "$DEPS/openssl-$(echo "$ARCHS" | cut -d' ' -f1)/include" "$OSSL/include"
  lipo -create "${libs_ssl[@]}" -output "$OSSL/lib/libssl.a"
  lipo -create "${libs_crypto[@]}" -output "$OSSL/lib/libcrypto.a"
fi
lipo -info "$OSSL/lib/libssl.a"

# ---------------------------------------------------------------- Opus (static, per arch, then lipo)
OPUS="$DEPS/opus-$OPUS_TAG"
if [ ! -f "$OPUS/lib/libopus.a" ]; then
  log "Opus $OPUS_TAG ($ARCHS)"
  libs=()
  for arch in $ARCHS; do
    cmake -S "$SRC/opus" -B "$B/obj/opus-$arch" -G Ninja -DCMAKE_BUILD_TYPE=Release \
      -DCMAKE_OSX_ARCHITECTURES="$arch" -DOPUS_BUILD_PROGRAMS=OFF -DOPUS_BUILD_TESTING=OFF -DBUILD_TESTING=OFF \
      -DCMAKE_INSTALL_PREFIX="$DEPS/opus-$arch" >/dev/null
    cmake --build "$B/obj/opus-$arch" -j "$JOBS" >/dev/null
    cmake --install "$B/obj/opus-$arch" >/dev/null
    libs+=("$DEPS/opus-$arch/lib/libopus.a")
  done
  mkdir -p "$OPUS/lib"
  rm -rf "$OPUS/include"; cp -R "$DEPS/opus-$(echo "$ARCHS" | cut -d' ' -f1)/include" "$OPUS/include"
  lipo -create "${libs[@]}" -output "$OPUS/lib/libopus.a"
fi
lipo -info "$OPUS/lib/libopus.a"

# ---------------------------------------------------------------- webrtc-audio-processing (static, per arch, then lipo)
# baresip's webrtc_aec module (echo cancellation) needs it. Meson builds abseil as a subproject (forcefallback: never a
# Homebrew copy) and puts its objects into the one static library. Pinned by SHA-256.
WAP="$DEPS/webrtc-audio-processing-$WAP_VERSION"
WAP_LIB="$WAP/lib/libwebrtc-audio-processing-1.a"
if [ ! -f "$WAP_LIB" ]; then
  log "webrtc-audio-processing $WAP_VERSION ($ARCHS)"
  tarball="$SRC/webrtc-audio-processing-$WAP_VERSION.tar.xz"
  [ -f "$tarball" ] || curl -sSfL -o "$tarball" \
    "https://freedesktop.org/software/pulseaudio/webrtc-audio-processing/webrtc-audio-processing-$WAP_VERSION.tar.xz"
  echo "$WAP_SHA256  $tarball" | shasum -a 256 -c -
  rm -rf "$SRC/webrtc-audio-processing-$WAP_VERSION"; tar -xJf "$tarball" -C "$SRC"
  libs=()
  for arch in $ARCHS; do
    cross=()
    if [ "$arch" != "$(uname -m)" ]; then
      family="$arch"; [ "$arch" = arm64 ] && family=aarch64
      mkdir -p "$B/obj"
      cat > "$B/obj/meson-cross-$arch.ini" <<EOF
[binaries]
c = ['clang', '-arch', '$arch']
cpp = ['clang++', '-arch', '$arch']
ar = 'ar'
strip = 'strip'

[host_machine]
system = 'darwin'
cpu_family = '$family'
cpu = '$arch'
endian = 'little'
EOF
      cross=(--cross-file "$B/obj/meson-cross-$arch.ini")
    fi
    rm -rf "$B/obj/wap-$arch" "$DEPS/wap-$arch"
    meson setup "$B/obj/wap-$arch" "$SRC/webrtc-audio-processing-$WAP_VERSION" ${cross[@]+"${cross[@]}"} \
      --prefix="$DEPS/wap-$arch" --buildtype=release --default-library=static --wrap-mode=forcefallback >/dev/null
    ninja -C "$B/obj/wap-$arch" -j "$JOBS" >/dev/null
    meson install -C "$B/obj/wap-$arch" --quiet
    libs+=("$DEPS/wap-$arch/lib/libwebrtc-audio-processing-1.a")
  done
  mkdir -p "$WAP/lib"
  rm -rf "$WAP/include"; cp -R "$DEPS/wap-$(echo "$ARCHS" | cut -d' ' -f1)/include" "$WAP/include"
  lipo -create "${libs[@]}" -output "$WAP_LIB"
fi
lipo -info "$WAP_LIB"
# Its licence files stay with the cached library (mac/build/deps), for THIRD-PARTY-NOTICES.txt below. A cache from
# before this step has none: take them from the (pinned) tarball.
if [ ! -f "$WAP/licenses/PATENTS" ]; then
  tarball="$SRC/webrtc-audio-processing-$WAP_VERSION.tar.xz"
  [ -f "$tarball" ] || curl -sSfL -o "$tarball" \
    "https://freedesktop.org/software/pulseaudio/webrtc-audio-processing/webrtc-audio-processing-$WAP_VERSION.tar.xz"
  echo "$WAP_SHA256  $tarball" | shasum -a 256 -c -
  mkdir -p "$WAP/licenses"
  tar -xJf "$tarball" -C "$WAP/licenses" --strip-components 1 \
    "webrtc-audio-processing-$WAP_VERSION/webrtc/LICENSE" "webrtc-audio-processing-$WAP_VERSION/webrtc/PATENTS"
  mv "$WAP/licenses/webrtc/LICENSE" "$WAP/licenses/webrtc/PATENTS" "$WAP/licenses/" && rmdir "$WAP/licenses/webrtc"
fi

COMMON=(-G Ninja -DCMAKE_BUILD_TYPE=Release "-DCMAKE_OSX_ARCHITECTURES=$CMAKE_ARCHS"
        "-DOPENSSL_ROOT_DIR=$OSSL" -DOPENSSL_USE_STATIC_LIBS=TRUE)

# ---------------------------------------------------------------- libre
log "libre $RE_TAG"
cmake -S "$B/re" -B "$B/re/out" "${COMMON[@]}" -DLIBRE_BUILD_SHARED=OFF \
  -DUSE_BFCP=OFF -DUSE_PCP=OFF -DUSE_RTMP=OFF >/dev/null
cmake --build "$B/re/out" --target re -j "$JOBS"

# ---------------------------------------------------------------- baresip
log "baresip $BARESIP_TAG (modules: $MODULES)"
cmake -S "$B/baresip" -B "$B/baresip/out" "${COMMON[@]}" -DSTATIC=ON \
  "-DRE_LIBRARY=$B/re/out/libre.a" "-DRE_INCLUDE_DIR=$B/re/include" "-DMODULES=$MODULES" \
  "-DOPUS_INCLUDE_DIR=$OPUS/include" "-DOPUS_LIBRARY=$OPUS/lib/libopus.a" \
  "-DWEBRTC_AEC_INCLUDE_DIR=$WAP/include/webrtc-audio-processing-1;$WAP/include" "-DWEBRTC_AEC_LIBRARY=$WAP_LIB" \
  -DCMAKE_CXX_STANDARD=17 2>&1 | tee "$B/baresip-configure.txt" | grep -E "MODULES_DETECTED" || true   # message() -> stderr
grep -q "MODULES_DETECTED=.*webrtc_aec" "$B/baresip-configure.txt" || { echo "baresip did not take the webrtc_aec module"; exit 1; }
cmake --build "$B/baresip/out" --target baresip -j "$JOBS"

# ---------------------------------------------------------------- engine (dylib + CLI + production static lib)
log "IVRTOP engine (mac/spike)"
cmake -S "$ROOT/mac/spike" -B "$B/spike-out" "${COMMON[@]}" "-DBUILD_ROOT=$B" \
  "-DOPUS_LIBRARY=$OPUS/lib/libopus.a" "-DWEBRTC_AP_LIBRARY=$WAP_LIB" >/dev/null
cmake --build "$B/spike-out" -j "$JOBS"

# ---------------------------------------------------------------- xcframework
log "IVRTOPSip.xcframework"
rm -rf "$DIST"/*; mkdir -p "$DIST/include"
libtool -static -no_warning_for_no_symbols -o "$DIST/libivrtop_sip.a" \
  "$B/spike-out/libivrtop_sip_static.a" "$B/baresip/out/libbaresip.a" "$B/re/out/libre.a" \
  "$OPUS/lib/libopus.a" "$WAP_LIB" "$OSSL/lib/libssl.a" "$OSSL/lib/libcrypto.a"
cp "$ROOT/windows/src/IVRTOP.Dialer.Native/native/ivrtop_sip.h" "$DIST/include/"
cat > "$DIST/include/module.modulemap" <<'EOF'
module IVRTOPSip {
    header "ivrtop_sip.h"
    link "z"
    link "resolv"
    link "c++"
    link framework "CoreFoundation"
    link framework "CoreAudio"
    link framework "AudioToolbox"
    link framework "AudioUnit"
    link framework "Security"
    link framework "SystemConfiguration"
    export *
}
EOF
xcodebuild -create-xcframework -library "$DIST/libivrtop_sip.a" -headers "$DIST/include" \
  -output "$DIST/IVRTOPSip.xcframework" >/dev/null
( cd "$DIST" && ditto -c -k --keepParent IVRTOPSip.xcframework IVRTOPSip.xcframework.zip )

# ---------------------------------------------------------------- THIRD-PARTY-NOTICES.txt (Settings > About in the app)
# The licence files of the exact sources built above, verbatim: BSD-3 and Apache-2.0 require their notices in what is
# distributed. mac/notices/header.txt says what the app is and lists them; the app's own GPL text closes the file.
log "THIRD-PARTY-NOTICES.txt"
NOTICES="$DIST/THIRD-PARTY-NOTICES.txt"
ossl_copyright="$(grep -E '^Copyright \(c\)' "$SRC/openssl/README.md" || true)"
[ -n "$ossl_copyright" ] || { echo "no Copyright line in OpenSSL's README.md"; exit 1; }
rule() { printf '\n\n'; printf '=%.0s' $(seq 1 100); printf '\n'; }
{
  cat "$ROOT/mac/notices/header.txt"
  rule; printf '1. libre %s - https://github.com/baresip/re\n\n' "$RE_TAG";            cat "$B/re/LICENSE"
  rule; printf '2. baresip %s - https://github.com/baresip/baresip\n\n' "$BARESIP_TAG"; cat "$B/baresip/LICENSE"
  rule; printf '3. Opus %s - https://opus-codec.org\n\n' "$OPUS_TAG";                  cat "$SRC/opus/COPYING"
  rule; printf '4. webrtc-audio-processing %s - https://gitlab.freedesktop.org/pulseaudio/webrtc-audio-processing\n\n' "$WAP_VERSION"
  cat "$WAP/licenses/LICENSE"; echo; cat "$WAP/licenses/PATENTS"
  rule; printf '5. Abseil 20230125.1 (inside webrtc-audio-processing) - https://abseil.io\n\n'
  printf 'Copyright The Abseil Authors. Licensed under the Apache License, Version 2.0; the full text is in section 6.\n'
  rule; printf '6. OpenSSL %s - https://www.openssl.org\n\n%s\n\n' "$OPENSSL_TAG" "$ossl_copyright"
  cat "$SRC/openssl/LICENSE.txt"
  rule; printf 'IVRTOP Dialer - GNU General Public License, version 3\n\n'; cat "$ROOT/LICENSE"
} | tr -d '\r' > "$NOTICES"
for want in "Baresip Foundation" "Xiph.Org" "WebRTC project authors" "Additional IP Rights Grant (Patents)" \
            "The OpenSSL Project Authors" "Apache License" "GNU GENERAL PUBLIC LICENSE"; do
  grep -q "$want" "$NOTICES" || { echo "THIRD-PARTY-NOTICES.txt: missing \"$want\""; exit 1; }
done
echo "notices: $NOTICES ($(wc -l < "$NOTICES" | tr -d ' ') lines)"

log "Checks"
lipo -info "$DIST/libivrtop_sip.a"
# Symbols go to a file first: "nm | grep -q" fails under pipefail (grep exits early, nm gets SIGPIPE).
missing=0
for arch in arm64 x86_64; do
  nm -gU -arch "$arch" "$DIST/libivrtop_sip.a" > "$B/dist-symbols-$arch.txt" 2>/dev/null || true
  for sym in ivr_abi_version ivr_init ivr_shutdown ivr_account_add ivr_call_make ivr_buddy_add ivr_audio_set_devices; do
    if ! grep -q " T _$sym$" "$B/dist-symbols-$arch.txt"; then echo "missing symbol ($arch): $sym"; missing=1; fi
  done
done
# the echo canceller is inside (baresip's module and the WebRTC library)
grep -q "webrtc_aec" "$B/dist-symbols-arm64.txt" || { echo "missing: baresip webrtc_aec module"; missing=1; }
grep -q "AudioProcessingBuilder" "$B/dist-symbols-arm64.txt" || { echo "missing: WebRTC AudioProcessing"; missing=1; }
echo "exported ivr_* functions: $(grep -c ' T _ivr_' "$B/dist-symbols-arm64.txt" || true) (arm64)"
[ "$missing" = 0 ] || exit 1
echo "engine: $(ls "$B/spike-out"/libivrtop_sip_bs.dylib) and $(ls "$B/spike-out/ivr_spike")"
echo "xcframework: $DIST/IVRTOPSip.xcframework.zip ($(du -h "$DIST/IVRTOPSip.xcframework.zip" | cut -f1))"
