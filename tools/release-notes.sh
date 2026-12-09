#!/usr/bin/env bash
# Prints the GitHub release notes for a tag: its section of CHANGELOG.md, then the download notes.
# Fails when CHANGELOG.md has no section for the tag, so a release is never published without one.
# Usage: tools/release-notes.sh v0.1.4 [CHANGELOG.md]
set -euo pipefail
tag="$1"
changelog="${2:-$(dirname "$0")/../CHANGELOG.md}"
section="$(awk -v tag="$tag" '
    /^## / { inside = (index($0, "## " tag " ") == 1 || $0 == "## " tag); next }
    inside' "$changelog" | tr -d '\r' | sed -e '/./,$!d')"
if [ -z "$section" ]; then
    echo "CHANGELOG.md has no section for $tag" >&2
    exit 1
fi
printf '%s\n\n' "$section"
cat <<'NOTES'
### Downloads
Windows x64. Run Setup to install for the current user, or extract the portable ZIP. The binaries are unsigned. SHA-256 files verify the downloads, and GitHub provides a build provenance attestation for Setup. Audio works out of the box with the included OpenAL Soft 1.23.1 (LGPL-2.0-or-later), a separate replaceable soft_oal.dll; its license and source are listed in licenses/portable-dependencies. Its complete source is attached as openal-soft-1.23.1.tar.bz2.
NOTES
