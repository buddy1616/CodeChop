# Native library QA

Run from the CodeChop checkout in an **x64 Native Tools Command Prompt for Visual Studio** with .NET 10 and LLVM on PATH. The C client needs the MSVC C compiler. The CODE client only needs codec and its usual LLVM tools.

```bat
dotnet build CodeChop.sln -c Release
set "CODEC=%CD%\CODE.CLI\bin\Release\net10.0\codec.exe"
cd examples\Libraries
set "LIBDIR=MathTools\bin\win-x64"
set "APPDIR=Consumer\bin\win-x64"
"%CODEC%" build MathTools\MathTools.codeproj
dumpbin /exports "%LIBDIR%\MathTools.dll"
ren MathTools\MathTools.code MathTools.code.saved
"%CODEC%" build Consumer\Consumer.codeproj
ren MathTools\MathTools.code.saved MathTools.code
"%APPDIR%\Consumer.exe"
cl /nologo /TC client.c /I"%LIBDIR%" "%LIBDIR%\MathTools.lib" /Fe:"%APPDIR%\client.exe"
"%APPDIR%\client.exe"
echo %ERRORLEVEL%
```

Expect add, flip and apply plus internal ABI entry points. Consumer prints
`library-ok` after 1,000 iterations. The C program exits with 0 after testing
addition, a by-value record and a native callback. It only needs the header
and import library to build and the DLL to run. The CODE consumer can rebuild
from the DLL, import library and metadata alone. Restore the renamed source
before rebuilding the library.

For static linking use a separate project in the same source directory.
The static archive and DLL import library have the same filename. This test
overwrites the import library, so rebuild the dynamic project afterwards.

```bat
powershell -NoProfile -Command "(Get-Content -Raw MathTools\MathTools.codeproj).Replace('DynamicLibrary','StaticLibrary') | Set-Content -Encoding ascii MathTools\Static.codeproj"
"%CODEC%" build MathTools\Static.codeproj
"%CODEC%" build Consumer\Consumer.codeproj
dumpbin /dependents "%APPDIR%\Consumer.exe"
"%APPDIR%\Consumer.exe"
"%CODEC%" build MathTools\MathTools.codeproj
```

Expect no MathTools.dll dependency in the static executable. A stale DLL may
remain in the output directory. Rebuild the consumer after changing the mode.

On Linux run `bash scripts/test-libraries.sh` from the repository root.
It builds in an isolated directory and rewrites the target and metadata paths
there. Install LLVM tools including llvm-ar and lld-link, a C/C++ compiler,
GNU binutils and libasan. Set CLANG and CODE_WINE to the paths of Clang and
wine64 for the Windows C build and Windows execution checks. Wine results
do not establish native Windows validation.
