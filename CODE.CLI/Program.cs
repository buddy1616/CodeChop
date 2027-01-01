using CODE.Compiler;
using CODE.Deployment;

const string usage = """
    codec [build|rebuild|run] file.code [more.code ...] [-o output]
    codec build|rebuild|clean|run|dependencies [file.codeproj|file.codesln]
    Without arguments, look in the current directory for a single .codesln, then a single .codeproj.
    Build, rebuild and run also accept a single .code when neither is present.
    Append -- args... to run to pass program arguments.
    Build options: --debug  --emit-ir  --stdlib DIR | --no-stdlib
    --target win-x64 | linux-x64 | linux-arm64 | uefi-x64 | freestanding-x64
      Overrides project target, then defaults to the host. Only host executables can run.
      win-x64: PE .exe    linux-x64: ELF executable
      Projects can build StaticLibrary (.lib or .a) and hosted DynamicLibrary (.dll or .so) with .codemeta.
      uefi-x64: PE32+ .efi, native efiMain, optional --boot-dir DIR
      freestanding-x64: ELF64 relocatable .o (no entry required) or linked Kernel .elf
      Firmware and freestanding builds exclude hosted and managed runtime features.
    -bootusb F: [-noformat] [-bootlabel CODEBOOT] [-bootkernel PATH] (Windows, uefi-x64 builds only)
      -bootkernel PATH also installs a verified ELF64 kernel at ChopOS\kernel.elf.
      Erases the selected partition after interactive confirmation. Over 30 GiB,
      replaces it with a 30 GiB partition. -noformat updates existing FAT32 only.
      Requires administrator access. Unsigned images may fail Secure Boot.
    -o PATH sets the artifact path (startup project for solutions).
    codec inspect-native library
    codec bind header.h|input.winmd --output file.code [--library name] [--binary path] [--debug dwarf-file]
      [--namespace name] [--target name] [-I directory] [-D definition] [--sysroot path] [--symbol name]
    codec pack [project|solution] [--target name] [--output directory]
    codec restore [project|solution] [--target name] [--offline] [--locked|--update]
    codec package publish archive.codepkg --repository directory
    codec package add id --version range [--source name] [--project file.codeproj]
    codec package remove id | list | search term [--source name] [--project file.codeproj]
    codec new path/name.codeproj [--freeball]
    """;

try
{
    if (args is ["--help"] or ["-h"])
    {
        Console.WriteLine(usage);
        return 0;
    }
    if (args is ["new", _] or ["new", _, "--freeball"])
    {
        Console.WriteLine(Project.Create(Path.ChangeExtension(args[1], ".codeproj"), args.Length == 3));
        return 0;
    }

    if (args.Length == 0) throw new ArgumentException(usage);
    if (args is ["inspect-native",var binary]) { Console.Write(await NativeTools.Inspect(binary)); return 0; }
    if (args[0] == "bind") { await NativeTools.Bind(args[1..]); return 0; }
    if (args[0] == "package") return Packages.Command(args[1..]);
    var action = "build";
    if (args[0] is "build" or "run" or "rebuild" or "clean" or "dependencies" or "restore" or "pack")
    {
        action = args[0];
        args = args[1..];
    }

    int separator = action == "run" ? Array.IndexOf(args, "--") : -1;
    string[] arguments = separator < 0 ? [] : args[(separator + 1)..];
    if (separator >= 0) args = args[..separator];
    var requests = new PackageOptions();
    if (action is "pack" or "restore")
        requests = Packages.Parse(action, ref args);
    if (args.Length == 0) args = [Packages.Discover(action)];
    if (action is "pack" or "restore")
    {
        if (args.Length != 1 || Path.GetExtension(args[0]) is not (".codeproj" or ".codesln"))
            throw new ArgumentException(usage);
        await Project.Build(args[0], action, new BuildOptions(Target: requests.Target) { Packages = requests, Status = Console.WriteLine });
        return 0;
    }

    var usb = UsbOptions.Parse(ref args, action);
    var inputs = new List<string>();
    var options = new BuildOptions();
    string? output = null;
    for (int i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--target":
                if (++i == args.Length || options.Target != null) throw new ArgumentException(usage);
                options = options with { Target = NativeTarget.Select(args[i]).Name };
                break;
            case "--boot-dir":
                if (++i == args.Length || options.BootDirectory != null || string.IsNullOrWhiteSpace(args[i])) throw new ArgumentException(usage);
                options = options with { BootDirectory = Path.GetFullPath(args[i]) };
                break;
            case "-o":
                if (output != null || ++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i] == "-o")
                    throw new ArgumentException("Specify -o once with an output path.");
                output = Path.GetFullPath(args[i]);
                break;
            case "--debug": options = options with { Debug = true }; break;
            case "--emit-ir": options = options with { EmitIr = true }; break;
            case "--no-stdlib": options = options with { NoStdlib = true }; break;
            case "--stdlib":
                if (++i == args.Length || options.Stdlib != null) throw new ArgumentException(usage);
                options = options with { Stdlib = args[i] };
                break;
            default: inputs.Add(args[i]); break;
        }
    }
    if (options.NoStdlib && options.Stdlib != null) throw new ArgumentException(usage);
    args = inputs.Count == 0 && options.Debug ? [Packages.Discover(action)] : inputs.ToArray();
    options = options with { Output = output, Status = action == "run" ? null : Console.WriteLine };
    UsbDeployment? deployment = null;
    if (usb != null)
    {
        if (args.Any(x => x.EndsWith(".codesln", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Specify one UEFI project or CODE sources for -bootusb.");
        deployment = new UsbDeployment(usb, new WindowsStorage(), Console.Out);
        options = options with { BeforeCompile = deployment.Inspect };
    }
    string exe;
    if (args.Length == 1 && Path.GetExtension(args[0]) is ".codeproj" or ".codesln")
        exe = await Project.Build(args[0], action, options);
    else
    {
        if (args.Length == 0 || action is "clean" or "dependencies") throw new ArgumentException(usage);
        NativeTarget.Select(options.Target, action == "run");
        var files = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].EndsWith(".code", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Expected a .code file, got '{args[i]}'.\n{usage}");
            var path = Path.GetFullPath(args[i]);
            var name = Path.GetFileName(path);
            if (name.IndexOfAny(['*', '?']) < 0)
                files.Add(path);
            else
            {
                var matches = Directory.GetFiles(Path.GetDirectoryName(path)!, name);
                if (matches.Length == 0) throw new FileNotFoundException($"No sources match {args[i]}");
                files.AddRange(matches.Order(StringComparer.Ordinal));
            }
        }
        exe = await Project.BuildSources(files.Distinct(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray(), output, options);
    }
    if (action == "run")
    {
        var start = new System.Diagnostics.ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        await process.WaitForExitAsync();
        return process.ExitCode;
    }
    if (action != "dependencies") Console.WriteLine(exe);
    deployment?.Deploy(exe);
    return 0;
}
catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
