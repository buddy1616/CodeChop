#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build --nologo >/dev/null
compiler="$PWD/CODE.CLI/bin/Debug/net10.0/codec.dll"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
cp -r examples/Libraries/{MathTools,Consumer,client.c} "$work"
cd "$work"
codec() { dotnet "$compiler" build "$@" --emit-ir; }
reject() {
    if codec "$1" >log 2>&1; then echo "Unexpected success $1"; exit 1; fi
    grep -Ei "$2" log || { cat log; exit 1; }
}
lib=MathTools/MathTools.codeproj
app=Consumer/Consumer.codeproj
cp "$lib" original
cp "$app" consumer
for target in linux-x64 win-x64; do
    dir=MathTools/bin/$target
    out=Consumer/bin/$target
    for kind in DynamicLibrary StaticLibrary; do
        sed "s/DynamicLibrary/$kind/;s/win-x64/$target/g" original >"$lib"
        sed "s/win-x64/$target/g" consumer >"$app"
        codec "$lib"
        mv MathTools/MathTools.code saved
        codec "$app"
        mv saved MathTools/MathTools.code
        if [[ $target == linux-x64 ]]; then
            "$out/Consumer" | grep -Fx library-ok
            if [[ $kind == DynamicLibrary ]]; then
                nm -D "$dir/MathTools.so" | grep ' T add$'
                cc client.c -I"$dir" "$dir/MathTools.so" -Wl,-rpath,"$PWD/$dir" -o client
                ./client
                c++ -fsyntax-only -I"$dir" client.c
                llc -relocation-model=pic -filetype=obj "$out/Consumer.ll" -o app.o
                cc -no-pie -fsanitize=address app.o "$dir/MathTools.so" -Wl,-rpath,"$PWD/$dir" -o lifetime
                ASAN_OPTIONS=detect_leaks=1:halt_on_error=1 ./lifetime | grep -Fx library-ok
                mv "$dir/MathTools.so" saved
                reject "$app" 'Missing library artifact'
                mv saved "$dir/MathTools.so"
            else
                if readelf -d "$out/Consumer" | grep MathTools; then exit 1; fi
            fi
        else
            if [[ $kind == DynamicLibrary ]]; then
                objdump -p "$dir/MathTools.dll" >exports
                grep -w 'add' exports
                if command -v "${CLANG:-clang}" >/dev/null; then
                    "${CLANG:-clang}" --target=x86_64-pc-windows-msvc -ffreestanding -isystem "$(cc -print-file-name=include)" -I"$dir" -c client.c -o client.obj
                    lld-link /entry:main /subsystem:console /nodefaultlib client.obj "$dir/MathTools.lib" "/out:$out/client.exe"
                    if [[ -n ${CODE_WINE:-} ]]; then (cd "$out" && "$CODE_WINE" client.exe); fi
                fi
            fi
            if [[ -n ${CODE_WINE:-} ]]; then (cd "$out" && "$CODE_WINE" Consumer.exe) | tr -d '\r' | grep -Fx library-ok; fi
        fi
        echo "PASS $target $kind"
    done
done
meta=$dir/MathTools.codemeta
mv "$meta" saved
reject "$app" 'Missing library metadata'
for pair in 'x86_64/arm64' '"abi": 2/"abi": 1' 'secret/changed'; do
    sed "s/$pair/g" saved >"$meta"
    reject "$app" 'incompatible|interface'
done
mv saved "$meta"
echo 'let x = make(1).secret;' >Consumer/Main.code
reject "$app" 'inaccessible'
echo 'helper(1);' >Consumer/Main.code
reject "$app" 'unknown|matching|undefined'
echo 'add(1, 2);' >MathTools/Extra.code
reject "$lib" 'Top-level'
echo 'namespace Bad { string bad() { return "oops"; } }' >MathTools/Extra.code
echo '{"outputName":"Bad","outputType":"StaticLibrary","exports":["Bad.bad"],"nativeExports":{"Bad.bad":"bad"}}' >"$lib"
reject "$lib" 'Unsupported native export'
echo 'namespace Other { int add(int x,int y) { return x - y; } }' >MathTools/Extra.code
echo '{"outputName":"Other","outputType":"StaticLibrary","target":"win-x64","exports":["Other.add"]}' >"$lib"
codec "$lib"
sed -i 's@\["../MathTools@["../MathTools/bin/win-x64/Other.codemeta","../MathTools@' "$app"
echo 'add(1, 2);' >Consumer/Main.code
reject "$app" 'Ambiguous'
echo 'def minus as Other.add; Terminal.sendLine(minus(2, 1));' >Consumer/Main.code
codec "$app"
mkdir bare
echo 'int add(int x, int y) { return x + y; }' >bare/Main.code
echo '{"outputName":"Bare","outputType":"StaticLibrary","target":"freestanding-x64","exports":["main.add"],"nativeExports":{"main.add":"sum"}}' >bare/Test.codeproj
codec bare/Test.codeproj
nm bare/bin/freestanding-x64/Bare.a | grep ' T sum$'
echo 'PASS negative tests, qualification and freestanding archive'
mkdir api downstream
cat >api/Tools.code <<'CODE'
namespace Tools {
    int twice(int x) { return x + x; }
    long twice(long x) { return x + x; }
    private string twice(string x) { return x + x; }
    private int hidden() { return 1; }
    int fail(int x) { return 20 / x; }
}
CODE
api=api/Tools.codeproj
echo '{"outputName":"Tools","outputType":"DynamicLibrary","exports":["Tools.twice","Tools.fail"],"nativeExports":{"Tools.fail":"checkedDivide"}}' >"$api"
codec "$api" --target linux-x64
echo '{"outputName":"Overload","entryPoint":"Freeball","compiledReferences":["../api/bin/linux-x64/Tools.codemeta"]}' >downstream/Test.codeproj
echo 'int i = twice(21); long n = twice(5000000000); Terminal.sendLine(i); Terminal.sendLine(n);' >downstream/Test.code
codec downstream/Test.codeproj --target linux-x64
test "$(downstream/bin/linux-x64/Overload)" = $'42\n10000000000'
echo 'extern int checkedDivide(int); int main(void) { return checkedDivide(0); }' >fail.c
cc fail.c api/bin/linux-x64/Tools.so -Wl,-rpath,"$PWD/api/bin/linux-x64" -o fail
if ./fail >report 2>&1; then exit 1; else test "$?" = 1; fi
grep -i 'zero' report
sed -i 's/Tools.fail":"checkedDivide/Tools.twice":"overloaded/' "$api"
reject "$api" 'unambiguous'
sed -i 's/Tools.twice/Tools.hidden/g' "$api"
reject "$api" 'inaccessible'
echo '{"outputName":"Tools","outputType":"DynamicLibrary","target":"freestanding-x64","exports":["Tools.twice"]}' >"$api"
reject "$api" 'Unsupported'
echo 'PASS CODE overloads, exception barrier and rejected exports'
# Verify a real CODE throw never crosses a foreign stack frame.
echo 'int fail(int x) { throw new Exception("boundary"); }' >api/Tools.code
echo '{"outputName":"Tools","outputType":"DynamicLibrary","exports":["main.fail"],"nativeExports":{"main.fail":"checkedDivide"}}' >"$api"
codec "$api" --target linux-x64
if ./fail >report 2>&1; then exit 1; else test "$?" = 1; fi
grep -F 'Unhandled Exception: boundary' report
echo 'int other() { return 0; }' >>api/Tools.code
echo '{"outputName":"Tools","outputType":"DynamicLibrary","exports":["main.fail","main.other"],"nativeExports":{"main.fail":"duplicate","main.other":"duplicate"}}' >"$api"
reject "$api" 'duplicate native export'
echo 'PASS unhandled exception boundary and duplicate native names'
