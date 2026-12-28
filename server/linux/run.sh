#!/usr/bin/env bash
set -euo pipefail
umask 077
cd "$(dirname "$0")/../.."
[[ $(uname -sm) == "Linux x86_64" ]] || { echo "Requires Linux x86_64"; exit 2; }
if [[ -x sdk/dotnet ]]; then export DOTNET_ROOT="$PWD/sdk" PATH="$PWD/sdk:$PATH"; fi
export DOTNET_CLI_HOME="$PWD/home"
export LD_LIBRARY_PATH="$PWD/deps/usr/lib/x86_64-linux-gnu${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
if [[ ${1:-} == build || ${1:-} == native ]]; then
    if command -v gcc >/dev/null; then cc=(gcc); else cc=("$PWD/zig-x86_64-linux-0.14.1/zig" cc); fi
    if [[ ! -f box.tar.gz ]]; then
        curl -fsSL https://codeload.github.com/erincatto/box2d/tar.gz/refs/tags/v3.1.1 -o box.tar.gz
    fi
    echo 'fb6ef914b50f4312d7d921a600eabc12318bb3c55a0b8c0b90608fa4488ef2e4  box.tar.gz' | sha256sum -c -
    tar xf box.tar.gz
    (cd box2d-3.1.1 && "${cc[@]}" -std=gnu17 -O2 -DNDEBUG -DBOX2D_SHARED -DBOX2D_EXPORTS -Iinclude -Isrc -fPIC -shared src/*.c -o ../libbox2d.so -lm -pthread)
    "${cc[@]}" -shared -fPIC -O2 server/linux/colors.c -o libimgui.so
    if [[ $1 == build ]]; then dotnet build server/headless -c Release; fi
    exit
fi
save=${WM_SAVE:-.tools/world-test.save}
for item in refs/Torpedia.dll refs/TorpediaML.Loader.dll Content/Core/mod.toml libbox2d.so libimgui.so "$save"; do
    [[ -f "$item" ]] || { echo "Missing $item" >&2; exit 2; }
done
unset DISPLAY WAYLAND_DISPLAY
export DOTNET_ReadyToRun=0
ulimit -c 0
exec dotnet server/headless/bin/Release/net10.0/Watchmates.Headless.dll refs . "$save" "$@"
