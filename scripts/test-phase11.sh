#!/usr/bin/env bash
# Linux x64 host. Optional cross targets are selected by the environment.
set -euo pipefail
CODEC_DLL=${CODEC_DLL:-} CODE_WINE=${CODE_WINE:-} CODE_WINMD=${CODE_WINMD:-}
CODE_ARM64_CC=${CODE_ARM64_CC:-} CODE_ARM64_LOADER=${CODE_ARM64_LOADER:-}
cd "$(dirname "$0")/.."
repo=$PWD
fixture=$repo/tests/phase11
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
if [[ -z "$CODEC_DLL" ]]; then
    dotnet build CODE.CLI -c Release -o "$work/tools"
    CODEC_DLL=$work/tools/codec.dll
fi
codec() { dotnet "$CODEC_DLL" "$@"; }
cd "$work"
expect_error() {
    local message=$1
    shift
    if codec "$@" >log 2>&1; then echo "Unexpected success: $*"; exit 1; fi
    grep -Fiq "$message" log || { cat log; exit 1; }
}
arm_run() { qemu-aarch64 -L "$CODE_ARM64_LOADER" "$@"; }
matrix() (
    local t=$1 lib=libprobe.so
    mkdir "$t"
    cd "$t"
    case "$t" in
        win-x64)
            lib=probe.dll
            clang --target=x86_64-pc-windows-msvc -Wno-dll-attribute-on-redeclaration -c "$fixture/probe.c" -o probe.obj
            lld-link /dll /noentry /nodefaultlib /out:probe.dll probe.obj ;;
        linux-arm64)
            "$CODE_ARM64_CC" --sysroot="$CODE_ARM64_SYSROOT" -g -shared -fPIC "$fixture/probe.c" -o "$lib" ;;
        *) cc -shared -g -fPIC "$fixture/probe.c" -o "$lib" ;;
    esac
    codec inspect-native "$lib" >info
    grep -q exchangeWord info
    local debug=()
    if [[ "$t" != win-x64 ]]; then debug=(--debug "$lib"); fi
    codec bind "$fixture/probe.h" "${debug[@]}" --binary "$lib" --namespace Probe --target "$t" -I "$fixture" -D TEST=1 --output Probe.code
    cp "$fixture/Main.code" .
    echo "{\"outputName\":\"Demo\",\"entryPoint\":\"Freeball\",\"target\":\"$t\",\"references\":[{\"libraries\":[\"$lib\"],\"deploy\":[\"$lib\"]}]}" >Demo.codeproj
    codec build
    cd "bin/$t"
    case "$t" in
        win-x64) "$CODE_WINE" Demo.exe ;;
        linux-arm64) arm_run ./Demo ;;
        *) ./Demo ;;
    esac | tr -d '\r' | grep -Fx 'phase11 65530 47 2707161783'
    echo "PASS $t C layout, ABI, callback, varargs, PCG32 and entropy"
)
export CODE_PACKAGE_CACHE="$work/cache"
matrix linux-x64
# Consume the generated binding through both a C ABI export and a CODE package.
(
mkdir Wrapper Client
cd Wrapper
cc -shared -fPIC "$fixture/probe.c" -o libprobe.so
codec bind "$fixture/probe.h" --binary libprobe.so --namespace Probe --output Probe.code
echo '{"outputName":"Wrap","outputType":"DynamicLibrary","exports":["Wrapped.change","Probe.Word","Probe.Flags","Wrapped.bits"],"nativeExports":{"Wrapped.change":"roll","Wrapped.bits":"flip"},"generateHeader":true,"references":[{"libraries":["libprobe.so"],"deploy":["libprobe.so"]}]}' > Wrap.codeproj
cat > Wrapped.code <<'CODE'
namespace Wrapped {
    Probe.Word change(Probe.Word x) { return Probe.exchangeWord(x); }
    Probe.Flags bits(Probe.Flags f) { f.mode = 4u; return f; }
}
CODE
codec pack --output ../out
cat >caller.c <<'C'
#include "Wrap.h"
int main(void) {
    Probe_Word w = { .value = 8.25f };
    Probe_Flags f = { .delta = -8 };
    f = flip(f);
    return roll(w).value != 10.75f || f.mode != 4 || f.delta != -8;
}
C
cc -Ibin/linux-x64 caller.c -Lbin/linux-x64 -l:Wrap.so -Wl,-rpath,'$ORIGIN/bin/linux-x64' -o caller
./caller
cd ..
codec package publish out/wrap.1.0.0.linux-x64.codepkg --repository repository
cd Client
echo '{"outputName":"Check","entryPoint":"Freeball","packageSources":{"local":"../repository"},"packageReferences":[{"id":"wrap","version":"1.0.0"}]}' > Check.codeproj
cat > Client.code <<'CODE'
let word = new Probe.Word { value = 7.5f };
let f = new Probe.Flags { delta = -9 };
let g = Wrapped.bits(f);
if (Wrapped.change(word).value != 10.0f || g.mode != 4u || g.delta != -9) { throw new Exception("wrapper"); }
Terminal.sendLine("package-interop-ok");
CODE
codec restore --offline
codec run | grep -Fx package-interop-ok
)
cc -shared -fPIC "$fixture/entropy.c" -o fault.so
codec "$fixture/Failure.code" -o failure
LD_PRELOAD="$work/fault.so" ./failure | grep -Fx entropy-failed-safely
for stmt in 'let address = @f.x;' 'bump(ref f.x);'; do
    echo "native struct Flags { uint x : 3; } void bump(ref uint x) { x++; } Flags f; $stmt" >bad.code
    expect_error bitfield bad.code
done
echo 'native struct Bad { uint x : 33; } Bad f;' >bad.code
expect_error width bad.code
echo 'native union Bad { string x; } Bad f;' >bad.code
expect_error "Managed field" bad.code
echo 'extern "test" cdecl "f" void f(int a, ...); native struct S { int x; } S s; f(1,s);' >bad.code
expect_error "variadic argument" bad.code
echo 'struct Bad { unsigned x:0; };' >bad.h
expect_error 'zero' bind bad.h --library x.so --output Bad.code
echo 'PASS unsafe and unsupported declarations rejected'
if [[ -n "$CODE_WINE" ]]; then
    matrix win-x64
    codec "$fixture/COM.code" --target win-x64 -o com.exe
    "$CODE_WINE" com.exe | tr -d '\r' | grep -Fx 'COM 2 1 0'
else echo 'SKIP Windows execution (set CODE_WINE)'; fi
if [[ -n "$CODE_WINMD" ]]; then
    codec bind "$CODE_WINMD" --namespace Win --output Win.code --symbol GetModuleHandleW --symbol GetModuleHandleA \
        --symbol HWND --symbol POINT --symbol MAX_PATH --symbol IUnknown --symbol CY --symbol MESSAGEBOX_STYLE
    grep -q 'native union CY' Win.code
    grep -q 'IUnknownTable' Win.code
    echo 'if (Win.GetModuleHandleW(null) == null || Win.GetModuleHandleA(null) == null || sizeof(Win.POINT) != 8 || sizeof(Win.CY) != 8 || Win.MAX_PATH != 260u) { throw new Exception("Win32"); } Terminal.sendLine("winmd-ok");' >use.code
    codec Win.code use.code --target win-x64 -o use.exe
    if [[ -n "$CODE_WINE" ]]; then "$CODE_WINE" use.exe | tr -d '\r' | grep -Fx winmd-ok; fi
else echo 'SKIP Microsoft metadata (set CODE_WINMD)'; fi
if [[ -n "$CODE_ARM64_CC" && -n "$CODE_ARM64_LOADER" ]]; then
    matrix linux-arm64
    printf '<<BDSM\nNOP\n<<EOF\n' >bad.code
    expect_error 'x64 target' bad.code --target linux-arm64
    codec "$repo/tests/Phase9.code" --target linux-arm64 -o threads
    arm_run ./threads | grep -Fx phase9-ok
    cp -r "$repo/examples/Packages" packages
    cd packages
    codec pack --target linux-arm64 --output release
    for f in release/*.codepkg; do codec package publish "$f" --repository Repository; done
    codec inspect-native Numbers/bin/linux-arm64/Numbers.a >info
    grep -q 'Arch: aarch64' info
    cd App
    codec restore --offline --target linux-arm64
    codec build App.codeproj --target linux-arm64
    arm_run bin/linux-arm64/App | grep -Fx 'value 42 / 17'
    expect_error 'unavailable' restore --target linux-x64
    echo 'PASS ARM64 static and dynamic packages, ELF and target checks'
else echo 'SKIP ARM64 (set CODE_ARM64_CC, CODE_ARM64_SYSROOT and CODE_ARM64_LOADER)'; fi
