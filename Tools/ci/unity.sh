#!/usr/bin/env bash
# Runs Unity in batch mode for CI and local checks. Linux and macOS; on
# Windows use unity.ps1, which takes the same commands.
#
#   Tools/ci/unity.sh test-editmode [results.xml]
#   Tools/ci/unity.sh build <linux|windows|macos> [output path]
#   Tools/ci/unity.sh asset-editor <linux|windows|macos> [output path]
#
# "build" makes the game's player (Build/<target>/), "asset-editor" the
# asset editor's (Build/AssetEditor<target>/, docs/ASSETS.md "Builds").
#
# Finds the editor version in ProjectSettings/ProjectVersion.txt under the
# default Unity Hub folder, or uses $UNITY_EDITOR if set. The machine must
# already have an activated Unity license (docs/CI.md, "Unity licensing").
# This script never takes or prints license credentials.
set -euo pipefail

script="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/$(basename "${BASH_SOURCE[0]}")"
root="$(cd "$(dirname "$script")/../.." && pwd)"
cd "$root"

usage() { sed -n '5,7p' "$script" | sed 's/^# *//' >&2; exit 64; }

version="$(sed -n 's/^m_EditorVersion: *//p' ProjectSettings/ProjectVersion.txt | tr -d '\r')"
if [ -z "${UNITY_EDITOR:-}" ]; then
  case "$(uname -s)" in
    Darwin) UNITY_EDITOR="/Applications/Unity/Hub/Editor/$version/Unity.app/Contents/MacOS/Unity" ;;
    *)      UNITY_EDITOR="$HOME/Unity/Hub/Editor/$version/Editor/Unity" ;;
  esac
fi
if [ ! -x "$UNITY_EDITOR" ]; then
  echo "Unity $version not found at $UNITY_EDITOR. Install it from Unity Hub or set UNITY_EDITOR." >&2
  exit 69
fi

mkdir -p Logs
run_unity() {
  local log="$1"; shift
  echo "Unity $version: $*"
  set +e
  "$UNITY_EDITOR" -batchmode -nographics -projectPath "$root" -logFile "$log" "$@"
  local code=$?
  set -e
  if [ $code -ne 0 ]; then
    echo "Unity exited with $code. Last lines of $log:" >&2
    tail -n 60 "$log" >&2 || true
  fi
  return $code
}

case "${1:-}" in
  test-editmode)
    results="${2:-$root/Logs/editmode-results.xml}"
    # No -quit with -runTests: Unity quits by itself when the run ends.
    # Exit code 2 means tests failed, 3 means the run could not start.
    run_unity Logs/ci-editmode.log -runTests -testPlatform EditMode -testResults "$results"
    echo "Results: $results"
    ;;
  build|asset-editor)
    case "${2:-}" in
      linux)   target=Linux64 ;;
      windows) target=Win64 ;;
      macos)   target=OSXUniversal ;;
      *) usage ;;
    esac
    if [ "$1" = build ]; then
      method=OpenSkylines.Editor.PlayerBuild.BuildFromCommandLine
      log="Logs/ci-build-$2.log"
    else
      method=OpenSkylines.Editor.AssetEditorBuild.BuildFromCommandLine
      log="Logs/ci-asset-editor-$2.log"
    fi
    extra=()
    if [ -n "${3:-}" ]; then extra=(-buildOutput "$3"); fi
    run_unity "$log" -quit -buildTarget "$target" \
      -executeMethod "$method" ${extra[@]+"${extra[@]}"}
    ;;
  *) usage ;;
esac
