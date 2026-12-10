#!/usr/bin/env bash
# Run on the target Linux/macOS machine. This script fetches source and builds it locally.
set -euo pipefail

component=${1:-all}
case "$component" in
    all|physx|ffmpeg) ;;
    *) echo "Usage: bash tools/build-native-unix.sh [all|physx|ffmpeg]" >&2; exit 2 ;;
esac
case "$(uname -s)" in
    Linux) os=linux; extension=so ;;
    Darwin) os=osx; extension=dylib; rpath='-Wl,-rpath,@loader_path' ;;
    *) echo "Use tools/build-physx.ps1 and tools/fetch-ffmpeg.ps1 on Windows." >&2; exit 2 ;;
esac
case "$(uname -m)" in
    x86_64) arch=x64 ;;
    aarch64|arm64) arch=arm64 ;;
    *) echo "Unsupported architecture." >&2; exit 2 ;;
esac

root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
deps="$root/artifacts/native-sources/$os-$arch"
destination="$root/src/Vultured/native/$os-$arch"
mkdir -p "$deps" "$destination"

if [[ "$component" != ffmpeg ]]; then
    physx="$deps/MagicPhysX"
    commit=241d059094c22148c2913050ca9da571eb3aed76
    if [[ ! -d "$physx/.git" ]]; then
        git clone --branch 1.0.0 --depth 1 https://github.com/Cysharp/MagicPhysX "$physx"
    fi
    if [[ "$(git -C "$physx" rev-parse HEAD)" != "$commit" ]]; then
        echo "Expected MagicPhysX at $commit in $physx." >&2
        exit 1
    fi
    crate="$physx/src/libmagicphysx"
    # A clone patched by an older version of these files goes back to the tagged sources first.
    patches=("$root"/tools/physx-patches/*.patch)
    for patch in "${patches[@]}"; do
        if ! git -C "$physx" apply --reverse --check "$patch" 2>/dev/null; then
            git -C "$physx" checkout --quiet -- .
            git -C "$physx" apply "${patches[@]}"
            break
        fi
    done
    cp "$root/tools/physx-patches/Cargo.lock" "$crate/Cargo.lock"
    mkdir -p "$crate/vehicle2"
    cp "$root"/tools/physx-patches/vehicle2/* "$crate/vehicle2/"
    (cd "$crate" && cargo build --release --locked)
    built="$crate/target/release/libmagicphysx.$extension"
    # The Vehicle2 backend needs all of these; Mach-O names carry a leading underscore.
    if [[ "$os" == linux ]]; then exports=$(nm -D --defined-only "$built"); else exports=$(nm -gU "$built"); fi
    for name in abi create destroy set_params set_frictions reset step; do
        if ! grep -Eq " T _?engine_vehicle_$name$" <<<"$exports"; then
            echo "$built lacks the PhysX Vehicle2 export engine_vehicle_$name." >&2
            exit 1
        fi
    done
    echo "PhysX Vehicle2 exports present (7)"
    cp "$built" "$destination/libmagicphysx.$extension"
fi

if [[ "$component" != physx ]]; then
    source_path="$deps/ffmpeg-8.1"
    if [[ ! -d "$source_path/.git" ]]; then
        git clone --branch n8.1 --depth 1 https://github.com/FFmpeg/FFmpeg.git "$source_path"
    fi
    if [[ "$(git -C "$source_path" describe --tags --exact-match)" != n8.1 ]]; then
        echo "Expected FFmpeg n8.1 in $source_path." >&2
        exit 1
    fi
    native_dest="$destination/ffmpeg"
    prefix="$deps/ffmpeg-install"
    (
        cd "$source_path"
        config=(--prefix="$prefix" --enable-shared --disable-static --disable-programs --disable-doc
            --disable-gpl --disable-nonfree --disable-autodetect)
        if [[ "$os" == osx ]]; then
            config+=(--install-name-dir=@rpath --extra-ldflags="$rpath")
        else
            # Quote $ORIGIN through configure, make and the linker invocation.
            config+=(--extra-ldflags="-Wl,-rpath,'\$\$ORIGIN'")
        fi
        ./configure "${config[@]}"
        make -j "${JOBS:-4}"
        make install
    )
    mkdir -p "$native_dest"
    if [[ "$os" == linux ]]; then
        cp -L "$prefix/lib/"lib*.so.* "$native_dest/"
    else
        cp -L "$prefix/lib/"lib*.*.dylib "$native_dest/"
    fi
    cp "$source_path/COPYING.LGPLv2.1" "$native_dest/ffmpeg-LICENSE.txt"
fi

echo "Libraries staged in $destination."
