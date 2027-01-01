# CODE CLI

CODE (C-based Omni-Directional Envisionizer) is an experimental native language. Its command-line compiler is named `codec`.

See the [original 8-bit BDSM reference](docs/BDSM.md) and [x64 BDSM-86/64 dialect](docs/BDSM-x86.md).

## Phase 12 · Language and compiler maturation

Rebuild libraries and republish packages with **ABI 3** before updating
applications. See [language changes](SPEC.md#phase-12), [reflection, weak
handles and Unicode](StandardLibrary/README.md#phase-12-hosted-apis) and
[ABI migration](docs/library-abi.md).

```sh
codec run tests/phase12/Constants.code
codec build tests/phase12/Debug.code --debug
python3 scripts/test-phase12.py
python3 scripts/test-phase12.py --bench
```

The [Linux QA script and benchmark report](docs/phase12-qa.md) use LLVM inspection tools and runs GDB when available.
Add `--cross` with CODE_WINE, CODE_ARM64_CC, CODE_ARM64_SYSROOT,
CODE_ARM64_LOADER and qemu-aarch64 configured. `--libraries` limits it to
compiled library boundaries. The benchmark reports median elapsed time for
five process launches per workload, including startup and workload selection.
It checks equal results with project optimization on and off. Times depend on
host load. These are workload measurements, not isolated instruction costs.

Use `--debug` or set `"debug": true` in the project. ELF files carry DWARF
and Windows executables and DLLs get CodeView and an adjacent .pdb appended
to the output filename. Static archives carry object debug information.
For the fixture, run `gdb tests/phase12/Debug` and enter `break Debug.code:3`,
`run`, `print answer`, `next`, and `print seed`. Expect 42 then 31.
Optimizations may eliminate locals or merge locations. Ref parameters,
captured slots, synthetic frames, array internals and branch aliases have
limited debugger representation. Stripping removes external debug data.
Hosted exceptions retain a source origin and up to 24 caller locations during
CODE propagation, independent of debug mode. Rethrows can append frames and
shared failures can combine waiter histories. Foreign frames and native
faults are outside this mechanism.


## Phase 11 · Native foundations

CODE supports native unions, integer bitfields, C variadic imports and hosted
Linux ARM64. See [native tools and cross-compilation](docs/native.md) and
[Random, entropy and COM](StandardLibrary/README.md#random-and-entropy).

```sh
codec bind tests/phase11/probe.h --library libprobe.so --namespace Probe --target linux-x64 --output Probe.code
codec inspect-native ./libprobe.so
codec build App.codeproj --target linux-arm64
```

Run `bash scripts/test-phase11.sh` on Linux x64 with LLVM, libclang and a
C compiler. The [QA guide](docs/native.md#verification) lists the optional
environment settings for Windows, Win32 metadata and ARM64.

## Binary packages

Use `codec pack` to distribute compiled libraries and `codec restore` to
resolve project package references. Commit the generated `.codelock` and
run `codec restore --locked` on other machines. Builds use the verified
cache offline. See [package management](docs/packages.md) and the
[Windows walkthrough](examples/Packages/README.md). Run
`python3 scripts/test-packages.py` on Linux with OpenSSL installed for
the local and HTTPS regression suite.

## Start

With no arguments, `codec build`, `codec rebuild`, `codec clean`, `codec run` and `codec dependencies` look only in the current directory. A single `.codesln` takes priority over any `.codeproj` files. If there is no solution, the compiler looks for a single project. If neither exists, `build`, `rebuild` and `run` select a single `.code` file. Multiple matches at the first matching level require an explicit path. Use `codec run -- arg1 arg2` to pass arguments to the discovered application.

Install the .NET 10 SDK and LLVM 19 or newer with either `llc` or `clang`. Windows output requires `lld-link`. Linux output requires `cc` and the C development runtime. The compiler searches `CODE_LLVM_BIN`, then the bundled `llvm/bin` beside the application, then absolute directories on PATH, then `%ProgramFiles%\LLVM\bin` on Windows. It prefers `llc` within a directory and can compile LLVM IR with Clang when `llc` is absent.

On Windows, install LLVM from Command Prompt if needed.

```bat
winget install --id LLVM.LLVM -e
```

For a custom installation, set the tool directory in the shell that launches the CLI. For example, in Command Prompt use `set "CODE_LLVM_BIN=D:\LLVM\bin"`. Verify that the directory contains `clang.exe` or `llc.exe` plus `lld-link.exe`.

On the Debian x64 Codex image run `bash scripts/cloud-setup.sh` once and `source scripts/cloud-env.sh` in each shell instead.

```sh
dotnet build CodeChop.sln
dotnet run --project CODE.CLI -- --help
```

## Bundle LLVM with the CLI

Use an extracted or installed toolchain for the machine that will run the compiler. On Windows x64 the default LLVM root is `%ProgramFiles%\LLVM`. From the repository root in Command Prompt:

```bat
dotnet build CodeChop.sln -p:BundleLLVM=true
dotnet publish CODE.CLI -c Release -r win-x64 --self-contained true -p:BundleLLVM=true -o .\artifacts\codec
```

For another location add `"-p:LLVMRoot=D:\Tools\LLVM"` to either command. Point to the folder **containing** bin. For Visual Studio builds set the environment variable `BundleLLVM=true` and optionally `LLVMRoot` before launching Visual Studio.

Deploy the entire fresh publish folder. Self-contained publishing includes the .NET runtime for the compiler. The build copies llc (or clang), lld-link, ld.lld when available, and Windows bin DLLs alongside it under llvm/bin. Use a new output directory when changing toolchains. The tools run as separate processes. No LLVM sources are built or downloaded. The targets also copy root LICENSE* and NOTICE* files and files under third-party-licenses when present. Check redistribution terms and supply any missing notices for your distribution and runtime dependencies before sharing. Linux builds still need the system libraries for the LLVM executables and a C linker driver. Test Linux packaging with `bash scripts/test-bundled-llvm.sh /path/to/llvm`.

## What runs a .code file?

The compiler is written in C#. ANTLR parses CODE with Code.g4, the binder resolves CODE declarations, and LLVM.cs emits LLVM IR. LLVM turns that IR into a native object and the linker creates an executable. The resulting CODE program can run without codec, LLVM or .NET. For example, the instance method `void main()` in the Standard template is called by CODE's implicit bootstrap. C# requires a static Main for a conventional entry point.

## Phase 10.1 projects and dependencies

Add `"projectReferences": ["../MathTools/MathTools.codeproj"]` to a project to build and link an independent local library and its dependencies. Use `codec dependencies App.codeproj` to inspect the graph. Build and run reuse verified outputs. Rebuild forces compilation, and clean removes tracked products. No package download is performed.

See [project configuration](docs/projects.md) and the [Windows and Linux example](examples/Projects/README.md). Run `python3 scripts/test-projects.py` on Linux for graph and incremental build tests.

## Phase 10.0.1 native libraries

Rebuild ABI 1 and 2 libraries and applications together. [ABI 3](docs/library-abi.md) adds weak ownership and runtime type descriptors while retaining downstream inheritance and cross-module exceptions. See the [multi-library QA projects and Windows commands](examples/ABI2/README.md).

Build a StaticLibrary or DynamicLibrary project with explicit exports. CODE consumers use the generated .codemeta file and compiled artifacts. C and C++ clients can use a generated header. See [Compiled libraries](SPEC.md#compiled-libraries) and [Windows QA projects and CLI commands](examples/Libraries/README.md).

Run `bash scripts/test-libraries.sh` on Linux x64 to build both hosted x64 targets, exercise CODE and C consumers and verify the freestanding archive. Linux and freestanding archives need llvm-ar. Bundling includes it when available. Windows static libraries use lld-link.

## Phase 9.4 independent ChopOS kernel

The [two-image example](examples/ChopOS/README.md) lives entirely in this repository. Build from the repository root with LLVM 19 or later, lld-link and ld.lld.

```bat
codec build examples\ChopOS\Kernel\Kernel.codeproj
codec build examples\ChopOS\Loader\Loader.codeproj
```

The EFI application opens `\ChopOS\kernel.elf` on its own volume, reserves the exact linked address, loads the segments and exits Boot Services. The separate System V kernel initializes a physical page allocator, tests two pages and draws the results directly.

![Phase 9.4 QEMU framebuffer](examples/ChopOS/screen.png)

See [Windows deployment, standalone QA and VM checks](examples/ChopOS/README.md), [kernel output](SPEC.md#kernel-output) and [boot protocol and allocator](StandardLibrary/README.md#kernel-boot-protocol). Pass `-bootkernel PATH` with `-bootusb` to deploy both images. Use `-noformat` on a compatible FAT32 volume to preserve other files. Without it the selected partition is erased after confirmation. Phase 9.4 physical hardware remains untested.

## Phase 9.3 hardware and ChopOS

CODE supports [inline BDSM](docs/BDSM-x86.md), [volatile device access](SPEC.md#volatile-memory), [x64 processor utilities](StandardLibrary/README.md#x64-hardware) and an [independent framebuffer](StandardLibrary/README.md#graphics-and-handoff). The [ChopOS demo](https://github.com/buddy1616/ChopOS) obtains a GOP framebuffer, exits UEFI Boot Services, draws a status screen and halts with interrupts disabled.

Build both repositories as siblings. With codec on PATH, run the following from ChopOS.

```sh
codec build ChopOS.codeproj
python3 test-boot.py
```

The test uses QEMU and OVMF as described under [boot verification](#boot-verification). Close the emulator to stop the demo. The demo cannot return to the firmware menu after successful exit.

Run `bash scripts/test-hardware.sh` in CodeChop on Linux x64 with LLVM, GNU binutils and a C compiler. It runs ordinary instructions, checks optimized volatile IR and disassembles privileged operations. Set CODE_WINE to wine64 to execute the hosted Windows variant. `bash scripts/test-firmware.sh` also tests GOP layout, stale-key retry and framebuffer bounds with mock services.

## Phase 9.2 bootable USB deployment

**Back up the selected partition first.** On Windows x64, use a dedicated USB drive with a drive letter. Run the command in an interactive administrator console with Windows PowerShell, Storage, CIM and PnpDevice available. Only build trusted projects with trusted tools. The compiler never requests elevation or changes Windows boot configuration.

For the first deployment, replace F with your USB letter. This command **erases the selected partition** after confirmation.

```bat
codec build examples\Firmware\Hello.codeproj -bootusb F: -bootlabel ChopOS
```

Check the model, physical disk, size, partition list and proposed changes. Type the displayed drive letter and press Enter to proceed. Any other answer cancels. The default label is CODEBOOT. Partitions from 512 MiB through 30 GiB are formatted FAT32 in place, including existing FAT32, NTFS and exFAT data partitions. Larger partitions are deleted and replaced at the same offset by a 30 GiB FAT32 partition. Remaining space is left unallocated. Other partitions are never selected for removal. A failure after erasure starts can leave the media incomplete.

For subsequent builds on compatible FAT32 media, preserve unrelated files and the existing label with either command.

```bat
codec build examples\Firmware\Hello.codeproj -bootusb f -noformat
codec examples\Firmware\Hello.code --target uefi-x64 -bootusb F:\ -noformat
```

The compiler checks the whole disk for protected partitions and build files before compilation. Device identity must match again after confirmation. The local EFI stays in the normal output directory. Wait for verification and flushing to complete, safely eject the USB, then choose its x64 UEFI entry in the one-time firmware boot menu. Unsigned images may be rejected by Secure Boot. CODE never changes firmware security settings.

See [USB requirements and limits](SPEC.md#usb-deployment). The Windows provider has been exercised with mocks on Linux. The partitioned FAT32 boot test used QEMU and OVMF. Physical Windows storage operations and hardware boot remain unverified.

## Phase 9.1 firmware and freestanding targets

The [Hello example](examples/Firmware/Hello.code) boots directly in x64 UEFI firmware. CODE builds the application and its [firmware library](StandardLibrary/Firmware.uefi.code) through LLVM and LLD. The image has no OS, CRT or .NET imports.

```sh
codec build examples/Firmware/Hello.codeproj
codec examples/Firmware/Hello.code --target uefi-x64 -o BOOTX64.EFI --boot-dir media
codec tests/firmware/Module.code --target freestanding-x64 -o module.o
```

| Target | Product | Entry |
| --- | --- | --- |
| `win-x64` | Windows PE executable | Standard or Freeball |
| `linux-x64` | Linux x64 ELF executable | Standard or Freeball |
| `linux-arm64` | Linux AArch64 ELF executable | Standard or Freeball |
| `uefi-x64` | PE32+ EFI application | `nuint efiMain(Pointer imageHandle, Pointer systemTable)` by default |
| `freestanding-x64` | ELF64 relocatable object or fixed-address kernel | Optional for objects, required for kernels |

The CLI target overrides the project target. With neither set, codec uses the host. Use `codec run` only for a matching hosted executable. Firmware requires `lld-link`. A plain object needs only llc or Clang. See the [restricted language profile](SPEC.md#standalone-targets) and [firmware API](StandardLibrary/README.md#uefi-firmware).

The project builds `examples/Firmware/bin/uefi-x64/Hello.efi` and stages the same bytes at `examples/Firmware/bin/media/EFI/BOOT/BOOTX64.EFI`. To try it manually, copy the staged EFI directory onto an **existing FAT32 removable drive** at the volume root. Use a dedicated test drive and preserve any existing boot files. Select the drive in the one-time x64 UEFI boot menu. The sample is unsigned. Secure Boot may reject it unless signed with a trusted key. Without `-bootusb`, building and staging only write ordinary files.

### Boot verification

On Linux x64 run `bash scripts/test-firmware.sh` with GNU binutils, LLVM tools, a C compiler and the .NET SDK. Its test harness exercises the linked machine code with simulated protocol tables. For a real firmware boot in a VM run `python3 scripts/test-uefi.py` with QEMU on PATH and the 4 MiB OVMF code and variables files in `/usr/share/OVMF` or `OVMF_DIR`. The script boots a read-only virtual FAT USB device with no guest OS, captures the serial output and screen, sends Space and checks the return to the OVMF menu. It uses a temporary copy of the variables file. See the [verification record](docs/firmware.md).

![OVMF framebuffer displaying Hello, World! and the key prompt](docs/uefi-hello.png)

## Phase 9 native concurrency

```code
let count = new Atomic<int>(0);
let thread = new Thread(() => { count.increment(); });
thread.start();
thread.join();
Terminal.sendLine(count.load());

let pool = new ThreadPool(4);
try {
    let task = pool.submit<int>(() => { return 42; });
    Terminal.sendLine(task.getResult());
} finally { pool.shutdown(); }
```

Workers use native Windows or Linux threads. Join every started thread and shut down every pool. A failed worker throws into the caller at `join()` or `getResult()`. Atomic reference counts keep shared allocations alive. Protect mutable fields, captured variables and ordinary collections with synchronization.

See the [threading API](StandardLibrary/README.md#threading), [memory model](SPEC.md#concurrency) and [host dependencies](SPEC.md#freestanding-boundary). Run `codec run tests/Phase9.code` for a stress test or `dotnet run --file tests/Integration.cs` for the compiler suite. On Linux, `bash scripts/test-lifetime.sh` instruments worker lifetimes and `SANITIZE=1 bash scripts/test-interop.sh` tests foreign callbacks.

## Phase 8.1 pointers, references and casts

```code
void increment(ref int number) { number++; }

int number = (int)"41";
increment(ref number);
Terminal.sendLine("Count: " + number);
```

Use `ref` at both the declaration and call to change a caller's variable. Use `(string)number` for explicit formatting. A failed parse or checked object cast raises `InvalidCastException`. See [conversion rules](SPEC.md#explicit-casts) and the [executable examples](tests/Phase81.code).

### Native interoperability

CODE can link native libraries or resolve exports at runtime. Write bindings in CODE or generate them with `codec bind`. See the [ABI and syntax](SPEC.md#phase-8-native-interop), [library API and ownership rules](StandardLibrary/README.md#native-interop) and [C interoperability example](tests/native/App.code).

```code
native struct Point { int x; int y; }
Point p;
Pointer<int> coordinate = @p.x;
coordinate.value = 42;
Terminal.sendLine(p.x);
```

Run `bash scripts/test-interop.sh` on Linux with a C compiler to build the C probe and run its CODE client. Set `SANITIZE=1` for LLVM opt/llc and GCC AddressSanitizer checks. With Clang and lld-link available the script also cross-compiles a Windows DLL and client. Set `CLANG` to the Clang executable and `CODE_WINE` to Wine to run that client on Linux. The [sample bindings](tests/native/Bindings.code) use both library filenames. The [test script](scripts/test-interop.sh) shows target-specific project references and explicit deployment.

## Phase 7

The [language specification](SPEC.md#exceptions) covers native exceptions, callbacks and escaping closures. The [library reference](StandardLibrary/README.md) covers UTF-8 strings, files, directories, paths, process state and collections.

Try `codec run examples/ReadLines.code -- ../README.md` from the repository root. Arguments after `--` go to the executable in either entry mode. The CLI starts the program in the executable directory.

## Compile without a project

Save `Terminal.sendLine("Hello, World!");` in Hello.code. With the built `codec` apphost on PATH, run these commands in the source directory.

```sh
codec Hello.code
codec run Hello.code
codec Hello.code -o MyProgram.exe
```

From a repository checkout you can also use `dotnet run --project CODE.CLI -- run /path/to/Hello.code`. To compile several files as one program, use `codec Hello.code Utilities.code` or `codec build "*.code"`. The CLI expands * and ? in filenames within a single directory. Quote patterns for deterministic ordinal ordering by the compiler.

The CLI compiles the named application files alongside the selected standard library. Any top-level statements select Freeball, even if Program.main exists. Otherwise the compiler looks for Program.main. The output sits beside the first source, named Hello.exe on Windows or Hello on Linux. An explicit `-o` path is relative to the working directory and uses the exact filename. The host determines the binary format regardless of extension. Use a project to cross-compile.

## Native objects

Run `codec run examples/InlineData.code` to try embedded text, named struct fields and `foreach (item in items)`. Inferred loop variables now omit `let`. Recoverable failures can be caught by type. Fatal failures and unhandled exceptions report to stderr and exit with status 1.

Run `codec run examples/Collections.code` to try generic lists, dictionary indexing and foreach. The [collection implementations](StandardLibrary/Collections.code) are written in CODE.

Run `codec run examples/Constraints.code` to try Boolean class types, aliases and runtime narrowing. The example accepts a walking, talking person and skips a paused subclass.

Run `codec run examples/Inheritance.code --emit-ir` to see a call through a Walker reference dispatch to Person and use both superclass aliases. It prints `Ada is walking`.

Run `codec run examples/Objects.code --emit-ir` to try constructors, field initialization, shared references and independent instances. The Standard bootstrap constructs a real Program. Classes use reference identity, and generated native code reference-counts objects and dynamic strings. See [the specification](SPEC.md) for ownership, loop semantics and limitations.

## Terminal I/O and compiler options

Phase 2 changes the Standard entry method to `Program.main()`. Migrate old line output calls to `Terminal.sendLine(text)`.

```code
Terminal.send("Name? ");
let name = Terminal.receiveLine();
Terminal.sendLine("Hello, " + name + "!");
```

```sh
codec run examples/Greeting.code --emit-ir
codec build Hello.code --stdlib path/to/library
codec build Arithmetic.code --no-stdlib
```

Run inherits the terminal streams. `--emit-ir` preserves LLVM IR beside each executable, appending .ll to its output path. To inspect a Windows DLL call, build examples/Windows.code on Windows. The compiler copies [StandardLibrary](StandardLibrary) into build and publish outputs. Keep that directory beside codec or choose a different tree. Changes to deployed .code files take effect on the next compilation. Only reachable functions and their native dependencies enter code generation.

## CLI and tests

```sh
dotnet run --project CODE.CLI -- new demo/App.codeproj
dotnet run --project CODE.CLI -- run demo/App.codesln
dotnet run --project CODE.CLI -- new free/App.codeproj --freeball
dotnet run --project CODE.CLI -- build free/App.codeproj
dotnet run --file tests/Integration.cs
```

The CLI apphost is named `codec`. It also accepts `clean` and `rebuild`. Tests return nonzero on failure. The Windows DLL execution test runs on Windows or with CODE_WINE set to the path to wine64 on Linux. Both hosts verify the PE format.

For an additional Linux x64 lifetime check run `bash scripts/test-lifetime.sh`. It runs 200,000 iterations under a 16 MiB address-space limit, then instruments the emitted LLVM IR with AddressSanitizer and checks for leaks. It also exercises escaping closures and unwinding, and runs the Phase 7 fixture with a 32-descriptor limit. This requires opt, llc, GCC with libasan and prlimit.

## Development

The solution contains one project, `CODE.CLI`. Under `Compiler`, Analysis.cs indexes declarations, Binder.cs resolves bodies into the typed operations in Bound.cs, LLVM.cs lowers them, Lifetime.cs handles native layouts and ownership, and Native.cs invokes the toolchain. Terminal.code uses the same parser and binder as user sources. The integration checks run as a .NET 10 file-based app.

Generated ANTLR C# sources are checked in. After editing Code.g4, run this in `CODE.CLI/Compiler` with Java and the ANTLR 4.13.1 complete jar.

```sh
java -jar /path/to/antlr-4.13.1-complete.jar -Dlanguage=CSharp -package CODE.Compiler -no-listener -o Generated Code.g4
```

See [the language specification](SPEC.md) and [roadmap](ROADMAP.md).
