# ABI 2 multi-library QA

Core supplies a superclass, a derived class, a custom exception, closed generic
specializations and a native probe. Branch derives from Core and publishes open
templates. App creates subclasses and a diamond. The application exercises
overrides, reentrant calls, managed callbacks, native callback registration,
parallel exceptions, workers and cross-module ownership.

## Windows x64

From the repository root run these commands in PowerShell with .NET 10,
LLVM 19 or newer and lld-link available. Use a Developer PowerShell for Visual
Studio for the optional C client. This creates isolated copies under TEMP, so
the Linux projects in the checkout stay unchanged.

```powershell
dotnet build CodeChop.sln -c Release
$codec = (Resolve-Path CODE.CLI/bin/Release/net10.0/codec.exe).Path
$src = (Resolve-Path examples/ABI2).Path
$work = Join-Path $env:TEMP ("CODE-ABI2-" + [guid]::NewGuid())
foreach ($kind in 'DynamicLibrary','StaticLibrary') {
    $dir = Join-Path $work $kind
    foreach ($name in 'Core','Branch','App') {
        $folder = Join-Path $dir $name
        New-Item -ItemType Directory -Path $folder | Out-Null
        Copy-Item "$src/$name/*.code" $folder
        $project = "$folder/$name.codeproj"
        (Get-Content "$src/$name/$name.codeproj" -Raw).Replace('linux-x64','win-x64').Replace('DynamicLibrary',$kind) | Set-Content $project -Encoding ascii
        & $codec build $project
        if ($LASTEXITCODE) { throw "Build failed for $name" }
        if ($name -ne 'App') { Rename-Item "$folder/$name.code" "$name.saved" }
    }
    Push-Location "$dir/App"
    try { & $codec run } finally { Pop-Location }
    if ($LASTEXITCODE) { throw "App failed for $kind" }
}
```

Expect `abi2-ok` twice. Both libraries' original source files have already
been renamed when App compiles. Test native thread entry and .NET P/Invoke
from the same PowerShell session.

```powershell
$out = "$work/DynamicLibrary/App/bin/win-x64"
$env:PATH = "$out;$env:PATH"
cl /nologo /TC "$src/native.c" "$work/DynamicLibrary/Core/bin/win-x64/Core.lib" /Fe:"$out/native.exe" /Fo:"$out/native.obj"
& "$out/native.exe"
$LASTEXITCODE
dotnet run --file "$src/NativeClient.cs"
```

Expect exit code 0 from C and `P/Invoke OK` from C#. The C program calls
the DLL from eight native threads. The C# program is a foreign test host.
Neither uses CODE metadata or requires CODE callers to install a managed runtime.

## Linux x64

With codec on PATH, run from this directory.

```sh
codec build Core/Core.codeproj
codec build Branch/Branch.codeproj
codec run App/App.codeproj
```

Run `bash scripts/test-abi2.sh` from the repository root for isolated builds,
negative diagnostics, C and C# callers, a leak check and static linking.
The script also cross-compiles Windows binaries. Set CODE_WINE to wine64
and CLANG to Clang to execute Windows CODE and C clients under Wine.
