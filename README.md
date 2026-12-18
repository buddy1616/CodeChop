# CODE Studio

CODE (C-based Omni-Directional Envisionizer) is an experimental native language with a standalone compiler and a desktop IDE. The same IDE also edits Visual Studio solutions and builds C# with the SDK's Roslyn compiler.

## Start

Install the .NET 10 SDK and LLVM 19 or newer with either `llc` or `clang`. Windows output requires `lld-link`. Linux output requires `cc` and the C development runtime. The compiler searches `CODE_LLVM_BIN`, then the bundled `llvm/bin` beside the application, then absolute directories on PATH, then `%ProgramFiles%\LLVM\bin` on Windows. It prefers `llc` within a directory and can compile LLVM IR with Clang when `llc` is absent.

On Windows, install LLVM from Command Prompt if needed.

```bat
winget install --id LLVM.LLVM -e
```

For a custom installation, set the tool directory in the shell that launches the CLI or IDE. For example, in Command Prompt use `set "CODE_LLVM_BIN=D:\LLVM\bin"`. Verify that the directory contains `clang.exe` or `llc.exe` plus `lld-link.exe`.

The editor requires a graphical desktop. On the Debian x64 Codex image run `bash scripts/cloud-setup.sh` once and `source scripts/cloud-env.sh` in each shell instead.

```sh
dotnet build CodeChop.sln
dotnet run --project CODE.IDE
```

Choose **+ Standard** or **+ Freeball**. Save the project in its own empty directory. Edit Program.code, then click **Run**. Run saves open tabs, builds, and displays process output on exit. The executable in `bin/linux-x64` or `bin/win-x64` runs independently of the IDE and .NET. Choose **Project → Convert entry mode** to expose Standard's bootstrap. To reverse the conversion, restore the original Bootstrap.code first. The IDE refuses to delete customized bootstrap logic.

Double-click explorer entries to edit files, including solution and project manifests. Use Ctrl+S for Save All, Ctrl+F for search and Ctrl+H for replacement. Use **Project → Refresh explorer** after editing project membership. File renames and deletions operate on disk. Update explicit references yourself. CODE folding and the matching-bracket command use the compiler lexer.

## Visual Studio and C#

Open a trusted .sln, .slnx or .csproj. Select an executable startup project in the toolbar when running a solution. The explorer lists files on disk and simple linked Compile items. Project files and solutions are editable as text. Build, Rebuild and Clean use the installed dotnet SDK's MSBuild. Run uses the selected project with `dotnet run --no-build`. Click a located error in Problems to navigate to it. The compiler is Roslyn for C# and the independent LLVM pipeline for CODE.

Only build trusted projects. MSBuild can execute arbitrary tasks and restore NuGet dependencies. Install any SDKs, platform workloads or package access your solution needs. The IDE does not emulate Visual Studio's project system, evaluate conditional items in the tree, or supply legacy .NET Framework tooling. The console captures output without interactive input. Stop cancels managed builds and running applications.

## Bundle LLVM with the CLI or IDE

Use an extracted or installed toolchain for the machine that will run the compiler. On Windows x64 the default LLVM root is `%ProgramFiles%\LLVM`. From the repository root in Command Prompt:

```bat
dotnet build CodeChop.sln -p:BundleLLVM=true
dotnet publish CODE.CLI -c Release -r win-x64 --self-contained true -p:BundleLLVM=true -o .\artifacts\codec
```

For another location add `"-p:LLVMRoot=D:\Tools\LLVM"` to either command. Point to the folder **containing** bin. For Visual Studio builds set the environment variable `BundleLLVM=true` and optionally `LLVMRoot` before launching Visual Studio. Publish CODE.IDE the same way to bundle its native tools. C# project builds still require an SDK.

Deploy the entire fresh publish folder. Self-contained publishing includes the .NET runtime for the compiler. The build copies llc (or clang), lld-link and Windows bin DLLs alongside it under llvm/bin. Use a new output directory when changing toolchains. The tools run as separate processes. No LLVM sources are built or downloaded. The targets also copy root LICENSE* and NOTICE* files and files under third-party-licenses when present. Check redistribution terms and supply any missing notices for your distribution and runtime dependencies before sharing. Linux builds still need the system libraries for the LLVM executables and a C linker driver. Test Linux packaging with `bash scripts/test-bundled-llvm.sh /path/to/llvm`.

## What runs a .code file?

The compiler is written in C#. ANTLR parses CODE with Code.g4, the binder resolves CODE declarations, and Native.cs emits LLVM IR. LLVM turns that IR into a native object and the linker creates an executable. Roslyn is used for C# projects only. The resulting CODE program can run without codec, LLVM or .NET. For example, the instance method `void Main()` in the Standard template is called by CODE's implicit bootstrap. C# requires a static Main for a conventional entry point.

## Compile without a project

Save `Console.WriteLine("Hello, World!");` in Hello.code. With the built `codec` apphost on PATH, run these commands in the source directory.

```sh
codec Hello.code
codec run Hello.code
codec Hello.code -o MyProgram.exe
```

From a repository checkout you can also use `dotnet run --project CODE.CLI -- run /path/to/Hello.code`. To compile several files as one program, use `codec Hello.code Utilities.code` or `codec build "*.code"`. The CLI expands * and ? in filenames within a single directory. Quote patterns for deterministic ordinal ordering by the compiler.

Only the named files participate. Any top-level statements select Freeball, even if Program.Main exists. Otherwise the compiler looks for Program.Main. The output sits beside the first source, named Hello.exe on Windows or Hello on Linux. An explicit `-o` path is relative to the working directory and uses the exact filename. The host determines the binary format regardless of extension. Use a project to cross-compile.

## CLI and tests

```sh
dotnet run --project CODE.CLI -- new demo/App.codeproj
dotnet run --project CODE.CLI -- run demo/App.codesln
dotnet run --project CODE.CLI -- new free/App.codeproj --freeball
dotnet run --project CODE.CLI -- build free/App.codeproj
dotnet run --project CODE.Tests
dotnet run --project CODE.IDE -- --smoke
```

The CLI apphost is named `codec`. It also accepts `clean` and `rebuild`. Tests are executable integration checks and return nonzero on failure. The headless smoke test pumps the Avalonia dispatcher and runs edited programs through the window's Run handler.

## Development

CODE.Compiler parses, binds and lowers CODE to LLVM IR. CODE.StandardLibrary supplies the native console routine. CODE.LanguageService shares compiler tokens and handles workspace operations. CODE.IDE uses Avalonia and AvaloniaEdit. CODE.CLI and CODE.Tests are separate executables.

Generated ANTLR C# sources are checked in. After editing Code.g4, run this in CODE.Compiler with Java and the ANTLR 4.13.1 complete jar.

```sh
java -jar /path/to/antlr-4.13.1-complete.jar -Dlanguage=CSharp -package CODE.Compiler -no-listener -o Generated Code.g4
```

See [the language specification](SPEC.md) and [roadmap](ROADMAP.md).
