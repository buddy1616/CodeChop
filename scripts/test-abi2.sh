#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet build --nologo >/dev/null
compiler="$PWD/CODE.CLI/bin/Debug/net10.0/codec.dll"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
repo=$PWD
cd "$work"
codec() { dotnet "$compiler" build "$1/$1.codeproj" --emit-ir; }
reject() {
    echo "$1" >App/Extra.code
    if codec App >report 2>&1; then echo "unexpected success: $1"; exit 1; fi
    grep -Ei "$2" report || { cat report; exit 1; }
    unlink App/Extra.code
}
for target in linux-x64 win-x64; do
    for kind in DynamicLibrary StaticLibrary; do
        mkdir "$target-$kind"
        cd "$target-$kind"
        for p in Core Branch App; do
            mkdir "$p"
            cp "$repo/examples/ABI2/$p/"*.code "$p/"
            sed "s/linux-x64/$target/g;s/DynamicLibrary/$kind/g" "$repo/examples/ABI2/$p/$p.codeproj" >"$p/$p.codeproj"
            codec "$p"
            mv "$p/"*.code "$p/saved.txt"
        done
        if grep -q 'allocated\|return item' Core/bin/$target/Core.codemeta; then exit 1; fi
        out=App/bin/$target
        if [[ $target == linux-x64 ]]; then
            "$out/App" | grep -Fx abi2-ok
            if [[ $kind == DynamicLibrary ]]; then
                cc -pthread "$repo/examples/ABI2/native.c" "$out/Core.so" -Wl,-rpath,"$PWD/$out" -o foreign
                ./foreign
                LD_LIBRARY_PATH="$PWD/$out:${LD_LIBRARY_PATH:-}" dotnet run --file "$repo/examples/ABI2/NativeClient.cs" | grep -F 'P/Invoke OK'
                llc -filetype=obj -relocation-model=pic "$out/App.ll" -o app.o
                cc -no-pie -fsanitize=address app.o "$out/Core.so" "$out/Branch.so" -Wl,-rpath,"$PWD/$out" -o lifetime
                ASAN_OPTIONS=detect_leaks=1:halt_on_error=1 ./lifetime | grep -Fx abi2-ok
                reject 'let x = new Left(1).secret;' 'Inaccessible'
                reject 'class D : Left, Right { D() : Left(1), Right(2) {} } let x = new D().value;' 'Ambiguous'
                reject 'let x = requireRoot(1);' 'constraint'
                reject 'let x = new Box<string>("bad");' 'unavailable'
                reject 'Branch.touch();' 'Inaccessible'
                sed -i 's/"abi": 2/"abi": 1/' Core/bin/$target/Core.codemeta
                reject 'int x = 0;' 'incompatible library ABI 1'
            fi
        elif [[ -n ${CODE_WINE:-} ]]; then
            (cd "$out" && "$CODE_WINE" App.exe) | tr -d '\r' | grep -Fx abi2-ok
            if [[ $kind == DynamicLibrary ]]; then
                "${CLANG:-clang}" --target=x86_64-pc-windows-msvc -ffreestanding -c "$repo/examples/ABI2/native.c" -o native.obj
                printf '%s\n' "LIBRARY kernel32.dll" EXPORTS CreateThread WaitForSingleObject CloseHandle >kernel.def
                lld-link /lib /machine:x64 /def:kernel.def /out:kernel.lib
                lld-link /entry:main /subsystem:console /nodefaultlib native.obj kernel.lib Core/bin/$target/Core.lib "/out:$out/native.exe"
                (cd "$out" && "$CODE_WINE" native.exe)
            fi
        else echo "SKIP Windows execution"; fi
        echo "PASS $target $kind build"
        cd ..
    done
done
