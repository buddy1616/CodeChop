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

    public static async Task Build(Compilation c, string output, bool windows, bool optimize)
    {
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
            await Tool("llc", "-mtriple=" + triple, "-filetype=obj", "-relocation-model=pic",
                optimize ? "-O2" : "-O0", "app.ll", "-o", "app.o");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            if (windows)
            {
                File.WriteAllText(Path.Combine(dir, "crt.def"), "LIBRARY msvcrt.dll\nEXPORTS\nputs\nexit\n");
                await Tool("lld-link", "/lib", "/machine:x64", "/def:crt.def", "/out:crt.lib");
                await Tool("lld-link", "/entry:main", "/subsystem:console", "/out:app.exe", "app.o", "crt.lib");
            }
            else await Tool("cc", "app.o", "-o", "app.exe");
            File.Copy(Path.Combine(dir, "app.exe"), output, true);
        }
        finally { Directory.Delete(dir, true); }
    }
}
