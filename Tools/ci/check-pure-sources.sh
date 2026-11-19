#!/usr/bin/env bash
# Lists .cs files under Assets/OpenSkylines that mention no Unity namespace
# but are not linked into DotNet/OpenSkylines.Pure or OpenSkylines.Pure.Tests.
# They are candidates for the plain .NET build; some stay out because they
# depend on a Unity-bound file (the build tells you). Informational only:
# always exits 0.
set -euo pipefail
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$root"

linked="$(cd DotNet && dotnet msbuild OpenSkylines.Pure/OpenSkylines.Pure.csproj -getItem:Compile 2>/dev/null; \
          dotnet msbuild OpenSkylines.Pure.Tests/OpenSkylines.Pure.Tests.csproj -getItem:Compile 2>/dev/null)" || true

grep -rLE '\b(UnityEngine|UnityEditor|Unity\.[A-Z])' --include='*.cs' Assets/OpenSkylines | sort | while read -r f; do
  if ! grep -q "\"FullPath\": \"[^\"]*/${f}\"" <<<"$linked"; then
    echo "not linked: $f"
  fi
done
