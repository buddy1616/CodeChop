using System.Diagnostics;

namespace CODE.Compiler;

public static class Processes
{
    public static Task<(int Exit, string Output)> Run(string dir, string tool, params string[] args)
        => Run(CancellationToken.None, dir, tool, args);

    public static async Task<(int Exit, string Output)> Run(CancellationToken cancellation, string dir, string tool, params string[] args)
    {
        cancellation.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(tool)
        {
            WorkingDirectory = dir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(cancellation); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        return (process.ExitCode, await stdout + await stderr);
    }
}

static class Native
{
    internal static string FindLlvmTool(params string[] names)
    {
        var paths = new List<string>();
        if (Environment.GetEnvironmentVariable("CODE_LLVM_BIN") is { Length: > 0 } bin)
            paths.Add(bin);
        paths.Add(Path.Combine(AppContext.BaseDirectory, "llvm", "bin"));
        paths.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        if (OperatingSystem.IsWindows())
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            paths.Add(Path.Combine(programFiles, "LLVM", "bin"));
        }

        foreach (var directory in paths)
        {
            var folder = directory.Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            foreach (var name in names)
            {
                var path = Path.Combine(folder, OperatingSystem.IsWindows() ? name + ".exe" : name);
                if (File.Exists(path)) return path;
            }
        }

        throw new FileNotFoundException($"Missing LLVM tool: {string.Join(" or ", names)}. " +
            "Install LLVM with Clang and LLD, then set CODE_LLVM_BIN to its bin directory or add it to PATH.");
    }

    public static async Task Build(Compilation c, string output, NativeTarget target, bool optimize, bool emitIr, LinkPlan plan, ulong? kernelAddress = null, string? entry = null)
    {
        var compiler = FindLlvmTool("llc", "clang");
        bool windows = target.Windows;
        var linker = target.Microsoft ? FindLlvmTool("lld-link") : "cc";
        string dir = Directory.CreateTempSubdirectory("codec-").FullName;
        async Task Tool(string tool, params string[] args)
        {
            var result = await Processes.Run(dir, tool, args);
            if (result.Exit != 0) throw new Exception($"{tool}: {result.Output}");
        }
        try
        {
            var backend = new LLVM(target);
            var ir = backend.Emit(c);
            File.WriteAllText(Path.Combine(dir, "app.ll"), ir);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            if (emitIr) File.WriteAllText(output + ".ll", ir);
            var level = optimize ? "-O2" : "-O0";
            if (Path.GetFileNameWithoutExtension(compiler) == "clang")
            {
                // The Windows LLVM installer can ship Clang without the standalone llc driver.
                await Tool(compiler, "--target=" + target.Triple, "-x", "ir", "-c", level, "app.ll", "-o", "app.o");
            }
            else
            {
                await Tool(compiler, "-mtriple=" + target.Triple, "-filetype=obj", "-relocation-model=pic",
                    level, "app.ll", "-o", "app.o");
            }
            if (!target.Hosted)
            {
                var artifact = "app.o";
                if (target.Firmware)
                {
                    artifact = "app.efi";
                    await Tool(linker, ["/machine:x64", "/subsystem:efi_application", "/entry:"+c.FirmwareEntry,
                        "/nodefaultlib", "/fixed:no", "/dynamicbase", "/include:code.anchor", "/out:"+artifact,
                        "app.o", ..plan.Inputs]);
                    ImageValidation.Efi(Path.Combine(dir, artifact));
                }
                else if (kernelAddress.HasValue)
                {
                    artifact = "kernel.elf";
                    if (plan.Inputs.Count != 0)
                    {
                        await Tool(FindLlvmTool("ld.lld"), ["-r", "-o", "combined.o", "app.o", .. plan.Inputs]);
                        ImageValidation.Elf(Path.Combine(dir, "combined.o"));
                    }
                    else ImageValidation.Elf(Path.Combine(dir, "app.o"));
                    File.WriteAllText(Path.Combine(dir, "kernel.ld"), $$"""
                        PHDRS { code PT_LOAD FLAGS(5); writable PT_LOAD FLAGS(6); }
                        SECTIONS {
                          . = {{kernelAddress.Value}};
                          .text : { *(.text .text.*) *(.rodata .rodata.*) } :code
                          . = ALIGN(4096);
                          .data : { *(.data .data.* .got .got.*) BYTE(0) } :writable
                          .bss (NOLOAD) : { *(.bss .bss.* COMMON) . = ALIGN(4096); } :writable
                          /DISCARD/ : { *(.comment .eh_frame* .note.GNU-stack .llvm_addrsig) }
                        }
                        """);
                    await Tool(FindLlvmTool("ld.lld"), ["-static", "-s", "--no-undefined", "--fatal-warnings",
                        "-z", "max-page-size=4096", "-T", "kernel.ld", "-e", entry!.Split('.').Last(),
                        "-o", artifact, plan.Inputs.Count == 0 ? "app.o" : "combined.o"]);
                    ImageValidation.Kernel(Path.Combine(dir, artifact), kernelAddress);
                }
                else
                {
                    if (plan.Inputs.Count != 0)
                    {
                        artifact = "combined.o";
                        await Tool(FindLlvmTool("ld.lld"), ["-r", "-o", artifact, "app.o", .. plan.Inputs]);
                    }
                    ImageValidation.Elf(Path.Combine(dir, artifact));
                }
                File.Copy(Path.Combine(dir, artifact), output, true);
                return;
            }
            if (windows)
            {
                var args = new List<string> { "/entry:main", "/subsystem:console", "/out:app.exe", "app.o" };
                foreach (var group in backend.Libraries)
                {
                    string prefix = "import" + args.Count;
                    // LLVM can turn initialization and copy loops into CRT
                    // calls after IR generation. LLD pulls only used symbols.
                    IEnumerable<string> exports = group.Key == target.CRuntime
                        ? group.Union(["memset", "memcpy", "memmove"])
                        : group;
                    File.WriteAllLines(Path.Combine(dir, prefix + ".def"), ["LIBRARY " + group.Key, "EXPORTS", .. exports.Select(e => backend.DataExports.Contains(e) ? e + " DATA" : e)]);
                    await Tool(linker, "/lib", "/machine:x64", "/def:" + prefix + ".def", "/out:" + prefix + ".lib");
                    args.Add(prefix + ".lib");
                }
                args.AddRange(plan.Paths.Select(path => "/libpath:" + path));
                args.AddRange(plan.Inputs);
                await Tool(linker, args.ToArray());
            }
            else await Tool(linker, ["app.o", "-o", "app.exe", ..plan.Inputs,
                ..plan.Paths.Distinct().Select(path=>"-L"+path),
                ..(plan.Copies.Count>0 ? new[]{"-Wl,-rpath,$ORIGIN"} : Array.Empty<string>()),
                ..backend.Libraries.Select(g=>g.Key).Concat(plan.Libraries).Distinct().Select(name=>"-l:"+name)]);
            File.Copy(Path.Combine(dir, "app.exe"), output, true);
        }
        finally { Directory.Delete(dir, true); }
    }
}
