using System.Diagnostics;
using System.Text;
using CODE.StandardLibrary;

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
    // All user methods take one pointer. Null represents an omitted argument.
    // Empty objects have no observable identity or state in this subset.
    static string Emit(Compilation compilation, bool windows)
    {
        var module = new StringBuilder(ConsoleApi.Runtime).AppendLine();
        var functions = new StringBuilder();
        var names = compilation.Bodies.Keys.Select((key, i) => (key, i))
            .ToDictionary(pair => pair.key, pair => "fn" + pair.i);
        names.Add(ConsoleApi.WriteLine, "writeLine");
        int id = 0;
        foreach (var (key, calls) in compilation.Bodies)
        {
            functions.AppendLine($"define internal void @{names[key]}(ptr %arg) {{");
            foreach (var call in calls)
            {
                string value = call.ForwardParameter ? "%arg" : "null";
                if (call.Literal is { } text)
                {
                    var bytes = Encoding.UTF8.GetBytes(text + "\0");
                    value = "@str" + id++;
                    var data = string.Concat(bytes.Select(b => $"\\{b:X2}"));
                    module.AppendLine($"{value} = private constant [{bytes.Length} x i8] c\"{data}\"");
                }
                functions.AppendLine($"  call void @{names[call.Target]}(ptr {value})");
            }
            functions.AppendLine("  ret void\n}");
        }
        module.Append(functions);
        if (windows) module.AppendLine("declare void @exit(i32)");
        module.AppendLine("define i32 @main() {");
        module.AppendLine($"  call void @{names[".#entry"]}(ptr null)");
        if (windows) module.AppendLine("  call void @exit(i32 0)");
        return module.AppendLine("  ret i32 0\n}").ToString();
    }

    static string FindLlvmTool(params string[] names)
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

    public static async Task Build(Compilation c, string output, bool windows, bool optimize)
    {
        var compiler = FindLlvmTool("llc", "clang");
        var linker = windows ? FindLlvmTool("lld-link") : "cc";
        string dir = Directory.CreateTempSubdirectory("codec-").FullName;
        async Task Tool(string tool, params string[] args)
        {
            var result = await Processes.Run(dir, tool, args);
            if (result.Exit != 0) throw new Exception($"{tool}: {result.Output}");
        }
        try
        {
            File.WriteAllText(Path.Combine(dir, "app.ll"), Emit(c, windows));
            string triple = windows ? "x86_64-pc-windows-msvc" : "x86_64-pc-linux-gnu";
            var level = optimize ? "-O2" : "-O0";
            if (Path.GetFileNameWithoutExtension(compiler) == "clang")
            {
                // The Windows LLVM installer can ship Clang without the standalone llc driver.
                await Tool(compiler, "--target=" + triple, "-x", "ir", "-c", level, "app.ll", "-o", "app.o");
            }
            else
            {
                await Tool(compiler, "-mtriple=" + triple, "-filetype=obj", "-relocation-model=pic",
                    level, "app.ll", "-o", "app.o");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            if (windows)
            {
                File.WriteAllText(Path.Combine(dir, "crt.def"), "LIBRARY msvcrt.dll\nEXPORTS\nputs\nexit\n");
                await Tool(linker, "/lib", "/machine:x64", "/def:crt.def", "/out:crt.lib");
                await Tool(linker, "/entry:main", "/subsystem:console", "/out:app.exe", "app.o", "crt.lib");
            }
            else await Tool(linker, "app.o", "-o", "app.exe");
            File.Copy(Path.Combine(dir, "app.exe"), output, true);
        }
        finally { Directory.Delete(dir, true); }
    }
}
