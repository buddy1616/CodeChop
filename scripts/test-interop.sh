#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
mkdir "$work/app" "$work/lib"
cp tests/native/App.code "$work/app"
cp tests/native/Bindings.code "$work/lib"
cc -pthread -fPIC -shared tests/native/probe.c -o "$work/lib/libprobe.so"
dotnet build --nologo >/dev/null
compiler="$PWD/CODE.CLI/bin/Debug/net10.0/codec.dll"
repo="$PWD"
cd "$work/app"
build_target() {
    cat >Demo.codeproj <<JSON
{"outputName":"Demo","entryPoint":"Freeball","target":"$1","references":[
 {"sources":["../lib/Bindings.code"],"searchPaths":["../lib"]},
 {"target":"linux-x64","libraries":["libprobe.so"],"deploy":["libprobe.so"]},
 {"target":"win-x64","libraries":["probe.dll"],"deploy":["probe.dll"]}]}
JSON
    dotnet "$compiler" build Demo.codeproj --emit-ir
}
build_target linux-x64
(cd bin/linux-x64 && ./Demo ./libprobe.so) | grep -Fx native-ok
echo 'PASS Linux x64 native interop'
if [[ "${SANITIZE:-0}" == 1 ]]; then
    (
        cd bin/linux-x64
        sed -e '1i target triple = "x86_64-pc-linux-gnu"' -e '/^define /s/) {/) sanitize_address {/' Demo.ll > check.ll
        opt -passes=asan check.ll -o check.bc
        llc -filetype=obj check.bc -o check.o
        cc -no-pie -fsanitize=address check.o -L. -lprobe -ldl -Wl,-rpath,'$ORIGIN' -o check
        ASAN_OPTIONS=detect_leaks=1:halt_on_error=1 ./check ./libprobe.so | grep -Fx native-ok
        echo 'PASS interop AddressSanitizer and LeakSanitizer'
    )
fi
# Dependency checks precede compilation, including for dynamically loaded files.
for dependency in missing.so invalid.so; do
    printf '{"outputName":"Bad","references":[{"deploy":["%s"]}]}\n' "$dependency" > Bad.codeproj
    head -c 128 /dev/zero >invalid.so
    if dotnet "$compiler" build Bad.codeproj >report 2>&1; then exit 1; fi
    grep -Eq 'Missing native dependency|Incompatible native library' report
done
echo 'PASS missing and incompatible library diagnostics'
if command -v "${CLANG:-clang}" >/dev/null && command -v lld-link >/dev/null; then
    "${CLANG:-clang}" --target=x86_64-pc-windows-msvc -O2 -c "$repo/tests/native/probe.c" -o probe.obj
    printf '%s\n' "LIBRARY kernel32.dll" EXPORTS CreateThread WaitForSingleObject CloseHandle >kernel.def
    lld-link /lib /machine:x64 /def:kernel.def /out:kernel.lib
    lld-link /dll /noentry /nodefaultlib /out:../lib/probe.dll probe.obj kernel.lib
    build_target win-x64
    if [[ -n "${CODE_WINE:-}" ]]; then
        (cd bin/win-x64 && "$CODE_WINE" Demo.exe probe.dll) | tr -d '\r' | grep -Fx native-ok
        echo 'PASS Windows x64 native interop via Wine'
    fi
fi
