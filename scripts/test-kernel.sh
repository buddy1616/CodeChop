#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build --nologo >/dev/null
codec() { dotnet CODE.CLI/bin/Debug/net10.0/codec.dll "$@"; }
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
codec build examples/ChopOS/Kernel/Kernel.codeproj --emit-ir
codec build examples/ChopOS/Loader/Loader.codeproj
elf=examples/ChopOS/Kernel/bin/freestanding-x64/kernel.elf
grep -q noredzone "$elf.ll"
readelf -h -l -S "$elf" >"$work/headers"
grep -q 'EXEC (Executable file)' "$work/headers"
grep -q 'NOBITS' "$work/headers"
test "$(grep -c ' LOAD ' "$work/headers")" = 2
if grep -Eq ' (DYNAMIC|INTERP|TLS|RELA) ' "$work/headers"; then exit 1; fi
codec tests/kernel/Pages.code --target freestanding-x64 -o "$work/check.o"
cc -O2 tests/kernel/driver.c "$work/check.o" -o "$work/check"
"$work/check" "$elf"
echo '{"outputType":"Kernel","outputName":"qa","entryPoint":"start","target":"freestanding-x64","loadAddress":50331648}' >"$work/test.codeproj"
echo 'void start(Pointer<Kernel.BootInfo> boot) { X64.halt(); }' >"$work/Entry.code"
codec build "$work/test.codeproj"
readelf -h "$work/bin/freestanding-x64/qa.elf" | grep -q '0x3000000'
echo 'void start(Pointer boot) { X64.halt(); }' >"$work/Entry.code"
if codec build "$work/test.codeproj" >"$work/log" 2>&1; then exit 1; fi
grep -Fq 'Pointer<Kernel.BootInfo>' "$work/log"
sed -i 's/50331648/50331649/' "$work/test.codeproj"
echo 'void start(Pointer<Kernel.BootInfo> boot) { X64.halt(); }' >"$work/Entry.code"
if codec build "$work/test.codeproj" >"$work/log" 2>&1; then exit 1; fi
grep -q 'page aligned' "$work/log"
echo 'PASS ELF linking, custom address, entry and diagnostics'
