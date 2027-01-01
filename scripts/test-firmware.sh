#!/usr/bin/env bash
# Linux x86-64. Test-only C supplies protocol slots to the linked machine code.
set -euo pipefail
cd "$(dirname "$0")/.."
repo=$PWD
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
dotnet build --nologo >/dev/null
codec() { dotnet "$repo/CODE.CLI/bin/Debug/net10.0/codec.dll" "$@"; }
reject() {
    local diagnostic=$1
    shift
    if codec "$@" >report 2>&1; then echo "Unexpected success $*"; exit 1; fi
    grep -Fiq "$diagnostic" report || { cat report; exit 1; }
}
mkdir "$work/demo"
cp examples/Firmware/Hello.code{,proj} "$work/demo/"
if [[ -n "${GNU_EFI_INCLUDE:-}" ]]; then
    cc -fsyntax-only -fshort-wchar -I"$GNU_EFI_INCLUDE" -I"$GNU_EFI_INCLUDE/x86_64" tests/firmware/layout.c
    echo 'PASS independent firmware header checks'
fi
cd "$work"
simulate() {
    local image="$1" offset
    offset=$(objdump -p "$image" | awk '/AddressOfEntryPoint/ {print $2}')
    local text=$(objdump -h "$image" | awk '$2==".text" {print $4}')
    local base=$(objdump -p "$image" | awk '/^ImageBase/ {print $2}')
    offset=$((16#$offset + 16#$base - 16#$text))
    objcopy -O binary -j .text -j .rdata "$image" sections
    objcopy -I binary -O elf64-x86-64 -B i386:x86-64 --rename-section .data=.text,alloc,load,readonly,code,contents --add-symbol image_entry=.text:$offset,global,function sections fixture.o
    # The EFI loader maps sections on page boundaries. Clang may emit aligned SIMD loads.
    objcopy --set-section-alignment .text=4096 fixture.o
    cc -Wall -Wextra -Wl,-z,noexecstack "$repo/tests/firmware/host.c" fixture.o -o simulate
    ./simulate "$2"
}

codec --help | grep -q freestanding-x64
codec --help | grep -q -- -bootusb
for target in win-x64 linux-x64 freestanding-x64; do
    reject 'requires uefi-x64' demo/Hello.code --target "$target" -bootusb F
done
reject 'requires a Windows host' build demo/Hello.codeproj -bootusb f: -noformat
reject 'drive letter' demo/Hello.code --target uefi-x64 -bootusb F:/wrong
reject 'USB options require' build demo/Hello.codeproj -bootlabel CODEBOOT
test ! -d demo/bin
echo 'PASS USB option validation before compilation on Linux'
codec rebuild demo/Hello.codeproj --emit-ir
image=demo/bin/uefi-x64/Hello.efi
cmp "$image" demo/bin/media/EFI/BOOT/BOOTX64.EFI
llvm-readobj --file-headers --coff-basereloc --coff-imports "$image" >headers
grep -q IMAGE_FILE_MACHINE_AMD64 headers
grep -q IMAGE_SUBSYSTEM_EFI_APPLICATION headers
grep -q DIR64 headers
if grep -E 'Import \{|DLLName' headers || grep -E 'malloc|@free|@main\(|@code.retain|@drop\.|@code.state|@code.argv' "$image.ll"; then exit 1; fi
simulate "$image" hello
echo 'PASS linked EFI console and keyboard using simulated firmware'
mkdir checks
cp "$repo/tests/firmware/Protocols.code" checks/
echo '{"target":"uefi-x64","entryPoint":"checkFirmware","outputName":"Protocols","optimize":true}' >checks/P.codeproj
echo '{"projects":["P.codeproj"],"startupProject":"P.codeproj"}' >checks/P.codesln
codec build checks/P.codesln
simulate checks/bin/uefi-x64/Protocols.efi protocols
echo 'PASS native layouts, UTF-16 and boot services using simulated firmware'
mkdir handoff
cp "$repo/tests/firmware/Handoff.code" handoff/
echo '{"target":"uefi-x64","entryPoint":"checkHandoff","outputName":"Exit","optimize":true}' >handoff/Test.codeproj
codec build handoff/Test.codeproj
simulate handoff/bin/uefi-x64/Exit.efi handoff
echo 'PASS GOP, final memory map, stale key retry, exit and framebuffer bounds'

echo 'nuint efiMain(Pointer h, Pointer t) { return success(); }' >entry.code
echo 'nuint success() { return 0; }' >extra.code
codec rebuild entry.code extra.code --target uefi-x64 -o BOOTX64.EFI --boot-dir media
cmp BOOTX64.EFI media/EFI/BOOT/BOOTX64.EFI
reject 'Cannot run' run demo/Hello.codeproj
reject 'Cannot run' run entry.code --target freestanding-x64
reject 'Cannot run' run entry.code --target win-x64
reject 'Unknown target' entry.code --target uefi-arm64
echo 'int efiMain(Pointer h, Pointer t) { return 0; }' >invalid.code
reject 'Expected nuint' invalid.code --target uefi-x64
echo 'Terminal.sendLine("host");' >host.code
codec host.code --target linux-x64
test "$(./host)" = host
codec host.code --target win-x64
test -s host.exe
echo 'PASS CLI formats, multi-file entry and incompatible run diagnostics'

mkdir module
cp "$repo/tests/firmware/Module.code" module/
echo '{"target":"win-x64","outputName":"Kernel","exports":["update","Bias","label"]}' >module/M.codeproj
codec build module/M.codeproj --target freestanding-x64 --emit-ir
obj=module/bin/freestanding-x64/Kernel.o
readelf -h "$obj" | grep -q 'REL (Relocatable file)'
test -z "$(llvm-nm -u "$obj")"
test "$(llvm-nm -g --defined-only --just-symbol-name "$obj" | LC_ALL=C sort | xargs)" = 'Bias label update'
grep -q cmpxchg "$obj.ll"
grep -q atomicrmw "$obj.ll"
echo 'extern int update(int *); extern const int Bias; extern const char label[]; int main(void) { int n=5; return update(&n)!=23 || n!=10 || Bias!=2 || label[1]!=79; }' >test.c
cc -no-pie test.c "$obj" -o test
./test
codec module/Module.code --target freestanding-x64
test -s module/Module.o
echo 'int addition() { return 9; }' >add.code
codec add.code --target freestanding-x64
echo '{"target":"freestanding-x64","outputName":"Combined","references":[{"target":"freestanding-x64","linkInputs":["../add.o"]},{"target":"win-x64","sources":["missing.code"]}]}' >module/Combined.codeproj
codec module/Combined.codeproj
llvm-nm module/bin/freestanding-x64/Combined.o | grep -q ' T addition'
echo 'PASS export selection, target override, object linking and native execution'

while IFS='|' read -r expected source; do
    echo "$source" >bad.code
    reject "$expected" bad.code --target freestanding-x64
done <<'CASES'
Managed classes|class A {} void f() { let x = new A(); }
Managed arrays|void f() { let a = [1,2,3]; }
Managed closures|void f() { let a = () => 1; }
Exceptions|void f() { throw new Exception(); }
Hosted external|extern "x.dll" cdecl "x" void x();
Dynamic string|void f() { let text = "a" + "b"; }
formatting|void f() { let text = (string)12; }
Unknown symbol|void f() { File.exists("a"); }
Unknown type|void f() { let a = new ThreadPool(2); }
CASES
echo 'PASS restricted runtime diagnostics'
