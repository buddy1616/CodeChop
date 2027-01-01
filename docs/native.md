# Native tooling and cross-compilation

## Generate C bindings

The compiler uses libclang's C API for header parsing. Install libclang on
the development host and set CODE_LIBCLANG to its absolute shared library
path if automatic discovery fails. This dependency is loaded only by the
C header command. No binding generator runs inside the resulting executable.

```sh
cc -g -fPIC -shared tests/phase11/probe.c -o libprobe.so
codec inspect-native libprobe.so
codec bind tests/phase11/probe.h --target linux-x64 --namespace Probe --binary libprobe.so --debug libprobe.so --output Probe.code
```

With only a header, use --library instead of --binary. Repeat -I directory
or --include directory and -D NAME=value or --define NAME=value. Use
--sysroot path when preprocessing against a cross SDK. Generate a separate
binding per target. The default target for headers is the host.

The generator walks C17 declarations in the main header and includes
non-system type declarations. It maps canonical widths, typedefs, named
record members, fixed arrays, signed 32-bit representable enum values,
C function pointers, native data, prototypes and variadic imports. Simple
integer macros become literal aliases. Unsupported macro expressions are
reported and skipped. A pointer to C char remains a pointer. Encoding,
ownership and nullability require the API contract. Original export names
are retained when a CODE keyword needs an underscore prefix.

Generation checks CODE record sizes, alignment and field bit offsets against
Clang before replacing the output. Unsupported constructs include unnamed
bitfields, anonymous nested records without a usable declaration, vector
types, unprototyped functions, multidimensional inline arrays, flexible array
members and variadic callbacks. A packed layout that cannot be expressed
fails validation. For C++ use an extern "C" wrapper with explicit handles,
release functions and a fixed error contract. C++ exceptions must stop
inside the wrapper.

Use generated files as normal project sources or reference them through
a source group. For example, with the Linux files above beside App.codeproj
and the binding in a sibling directory, use the following configuration.

```json
{
  "outputName": "App",
  "entryPoint": "Freeball",
  "references": [
    {
      "sources": ["../bindings/Probe.code"],
      "libraries": ["libprobe.so"],
      "deploy": ["libprobe.so"]
    }
  ]
}
```

For a compiled library or package, expose ordinary CODE functions wrapping
the generated imports and export their public native record types as well.
External declarations themselves are private implementation dependencies
of this distribution model. The [QA script](../scripts/test-phase11.sh)
builds a dynamic wrapper, verifies its generated C header from C, packs it
with the native dependency and runs a separate consumer.

## Inspect binaries

`codec inspect-native path` runs llvm-readobj on a PE DLL, ELF library or
archive. Read the file headers, symbol binding and section information,
COFF exports and imports, needed libraries, ELF versions, PE resources
and debug directories where present. Undefined entries are references.
An archive reports individual object members. Stripping can remove symbols
and debug sections. Export names alone cannot establish signatures.

Binding with --binary checks the image architecture and required export
names. ELF and archive symbol checking also uses llvm-nm. For an ELF binary
with DWARF, --debug can designate the binary or a separate debug file.
This option uses llvm-dwarfdump to corroborate names. The supplied header
or Win32 metadata defines types and calling conventions. Standalone DWARF
or PDB signature reconstruction is unsupported. Set CODE_LLVM_BIN to an
LLVM installation containing the optional tools. The minimal bundled
compiler toolchain may omit them.

## Windows metadata and COM

Use an explicit Windows.Win32.winmd from Microsoft's
Microsoft.Windows.SDK.Win32Metadata distribution. Repeat --symbol to select
a small interface. No automatic SDK downloads occur.

```powershell
codec inspect-native "$env:WINDIR\System32\kernel32.dll"
codec bind C:\SDK\Windows.Win32.winmd --namespace Win --symbol GetModuleHandleA --symbol GetModuleHandleW --symbol HWND --symbol POINT --symbol MAX_PATH --symbol IUnknown --symbol CY --output Win.code
codec tests\phase11\COM.code --target win-x64 -o ComTest.exe
.\ComTest.exe
```

Expected COM output is `COM 2 1 0`. The compiler reads metadata tables
without activating the assembly. It supports selected Windows.Win32
imports, integer constants, enums, simple handles, sequential records,
overlapping zero-offset unions and single-inheritance COM tables. ANSI
and wide entry points remain distinct. The test uses a synthetic IUnknown
object and real COM apartment initialization. See [ownership rules](../StandardLibrary/README.md#com-on-windows).

Use small unambiguous symbol sets. Architecture-specific variants sharing
a name, custom marshalling, arbitrary explicit offsets, managed references,
generic signatures, metadata arrays, delegates and multiple COM inheritance
can require handwritten declarations. Review native attributes and compare
the result with the target SDK before use. The tool does not host the CLR
in CODE applications or implement general managed or C++ interoperability.

## Linux ARM64

On a Linux ARM64 development host, use the ARM64 .NET 10 SDK, native LLVM
with the AArch64 backend, cc and glibc development files. Build the CLI
with `dotnet build CodeChop.sln`. The CLI selects linux-arm64 on this host.
For cross builds on an x64 host, use a working AArch64 Linux compiler driver
and matching headers, startup objects, linker and libraries. Example for a
Debian-style cross compiler whose sysroot is the host filesystem tree.

```sh
export CODE_ARM64_CC=aarch64-linux-gnu-gcc
export CODE_ARM64_SYSROOT=/
codec build examples/Projects/Demo.codesln --target linux-arm64
qemu-aarch64 -L /usr/aarch64-linux-gnu examples/Projects/App/bin/linux-arm64/App
```

Expected output is `pixels 21, width 8, unit 7`. CODE_ARM64_CC accepts an
executable path or command name. A driver named clang receives the target
triple automatically. Use a wrapper for additional linker flags. The
optional CODE_ARM64_SYSROOT is passed to the driver. Omit it when the driver
already selects its own sysroot. Use native reference searchPaths, libraries,
deploy and linkInputs for project-specific inputs. Rebuild after changing a
sysroot in place. A cross build cannot execute through codec run. Use a
target machine or a separate emulator command.

The target emits little-endian AArch64 ELF, uses AAPCS64, glibc, pthreads
and private futex operations. Linux ABI constants differ for stat and
SYS_futex. Architecture-specific standard library files use .arm64.code and
.x64.code. Libraries retain CODE ABI 2 and identify architecture aarch64 and
convention aapcs64. Package and lock targets stay separate. Windows ARM64,
32-bit ARM, ARM firmware and ARM inline assembly are outside this target.

## Verification

Run from the repository root on Linux x64. The script creates and cleans
temporary projects. The base run requires the .NET SDK, cc, LLVM tools
including llvm-readobj, llvm-nm and llvm-dwarfdump, and libclang. Set these
optional paths for the complete run, adjusting them to local installations.

```sh
export CODE_LIBCLANG=/usr/lib/x86_64-linux-gnu/libclang-19.so.1
export CODE_WINE=wine64
export CODE_WINMD=/opt/metadata/Windows.Win32.winmd
export CODE_ARM64_CC=aarch64-linux-gnu-gcc
export CODE_ARM64_SYSROOT=/
export CODE_ARM64_LOADER=/usr/aarch64-linux-gnu
bash scripts/test-phase11.sh
```

Windows checks also use clang and lld-link. Cross execution uses qemu-aarch64.
Omitted optional tool settings produce explicit skips. The [fixtures](../tests/phase11)
exercise packed and unpacked layouts, mixed arguments, aggregate returns,
callbacks, bit preservation, sign extension, exact PCG32 vectors, rejection
sampling, interrupted and failed entropy, COM ownership and package linking.

### Windows x64 smoke test

From the repository root in PowerShell with LLVM, libclang and codec
available, run the following. The script uses a fresh temporary directory.

```powershell
$fixture = (Resolve-Path tests\phase11).Path
$qa = Join-Path $env:TEMP ("code11-" + [guid]::NewGuid())
New-Item -ItemType Directory $qa
Push-Location $qa
clang --target=x86_64-pc-windows-msvc -Wno-dll-attribute-on-redeclaration -c "$fixture\probe.c" -o probe.obj
lld-link /dll /noentry /nodefaultlib /out:probe.dll probe.obj
codec inspect-native probe.dll
codec bind "$fixture\probe.h" --binary probe.dll --namespace Probe --target win-x64 --output Probe.code
codec "$fixture\Main.code" Probe.code -o Client.exe
.\Client.exe
codec "$fixture\COM.code" -o ComTest.exe
.\ComTest.exe
Pop-Location
```

Expect `phase11 65530 47 2707161783` and `COM 2 1 0`.
