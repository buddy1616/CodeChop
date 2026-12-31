using System.Text.Json;
using System.Text.Json.Serialization;

namespace CODE.Compiler;

public record BuildOptions(bool EmitIr = false, bool NoStdlib = false, string? Stdlib = null,
    string? Target = null, string? BootDirectory = null, string? Output = null)
{
    internal Action<NativeTarget, IEnumerable<string>>? BeforeCompile { get; init; }

    public IEnumerable<string> LibraryFiles()
    {
        if (NoStdlib) return [];
        var path = Stdlib ?? Path.Combine(AppContext.BaseDirectory, "StandardLibrary");
        if (!Directory.Exists(path))
        {
            if (Stdlib == null) return [];
            throw new DirectoryNotFoundException($"Missing standard library: {path}");
        }
        return Directory.EnumerateFiles(Path.GetFullPath(path), "*.code", SearchOption.AllDirectories).Order();
    }
}

public record Solution(string[] Projects, string StartupProject);
public record Project(string OutputName, string EntryPoint = "Standard", string? Target = null,
    string[]? Exclude = null, string[]? AdditionalSources = null, bool Optimize = false,
    string OutputType = "Exe", string DefaultNamespace = "main", LibraryReference[]? References = null,
    string? BootDirectory = null, string[]? Exports = null, ulong? LoadAddress = null,
    string[]? CompiledReferences = null, Dictionary<string,string>? NativeExports = null,
    bool GenerateHeader = false, string Version = "1.0.0",
    bool ExportGenericTemplates = false, string[]? Specializations = null, string[]? TemplateDependencies = null)
{
    public const string Hello = "Terminal.sendLine(\"Hello, World!\");";
    public const string Template = "class Program {\n    void main() {\n        " + Hello + "\n    }\n}\n";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public static T Read<T>(string file) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) ?? throw new InvalidDataException(file);
    public static void Save<T>(string file, T data) =>
        File.WriteAllText(file, JsonSerializer.Serialize(data, Json));

    public static string Create(string file, bool freeball)
    {
        file = Path.GetFullPath(file);
        var dir = Path.GetDirectoryName(file)!;
        var source = Path.Combine(dir, "Program.code");
        var solution = Path.ChangeExtension(file, ".codesln");
        if (new[] { source, file, solution }.Any(File.Exists)) throw new IOException("Project files already exist");
        Directory.CreateDirectory(dir);
        File.WriteAllText(source, freeball ? Hello + "\n" : Template);
        Save(file, new Project(Path.GetFileNameWithoutExtension(file), freeball ? "Freeball" : "Standard"));
        Save(solution, new Solution([Path.GetFileName(file)], Path.GetFileName(file)));
        return solution;
    }

    public IEnumerable<string> Sources(string dir)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };
        var excluded = (Exclude ?? []).Select(p => Path.GetFullPath(p, dir)).ToHashSet();
        return new[] { dir }.Concat((AdditionalSources ?? []).Select(p => Path.GetFullPath(p, dir)))
            .SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*.code", options) : [p])
            .Where(p => !excluded.Contains(p)).Distinct().Order();
    }

    public static async Task<string> Build(string file, string action = "build", BuildOptions? options = null)
    {
        options ??= new();
        file = Path.GetFullPath(file);
        var dir = Path.GetDirectoryName(file)!;
        if (file.EndsWith(".codesln"))
        {
            var solution = Read<Solution>(file);
            if (!solution.Projects.Contains(solution.StartupProject)) throw new InvalidDataException("Invalid startup project");
            string startup = "";
            foreach (var item in solution.Projects)
            {
                if (!item.EndsWith(".codeproj")) throw new InvalidDataException(item);
                bool selected = item == solution.StartupProject;
                var result = await Build(Path.GetFullPath(item, dir), !selected && action == "run" ? "build" : action,
                    selected ? options : options with { Output = null, BootDirectory = null });
                if (item == solution.StartupProject) startup = result;
            }
            return startup;
        }
        if (!file.EndsWith(".codeproj")) throw new InvalidDataException("Expected a CODE project or solution");
        var p = Read<Project>(file);
        var target = NativeTarget.Select(options.Target ?? p.Target, action == "run");
        bool library = p.OutputType is "StaticLibrary" or "DynamicLibrary";
        if (library)
        {
            if (target.Firmware || !target.Hosted && p.OutputType == "DynamicLibrary" || action == "run" || options.Output != null)
                throw new InvalidDataException($"Unsupported {action} or output override for {p.OutputType} on {target.Name}");
            target = target with { Extension = p.OutputType == "StaticLibrary" ? target.Windows ? ".lib" : ".a" : target.Windows ? ".dll" : ".so" };
        }
        else if (p.NativeExports != null || p.GenerateHeader || p.ExportGenericTemplates || p.Specializations != null || p.TemplateDependencies != null) throw new InvalidDataException("Native exports require a library");
        bool kernel = p.OutputType == "Kernel";
        if (kernel && target != NativeTarget.Bare || !kernel && p.LoadAddress != null)
            throw new InvalidDataException("Kernel output and loadAddress require a freestanding-x64 Kernel project");
        if (kernel) target = target with { Extension = ".elf" };
        if ((!library && !kernel && (p.OutputType != "Exe" && !(target == NativeTarget.Bare && p.OutputType == "Object"))) || string.IsNullOrWhiteSpace(p.OutputName) ||
            p.OutputName is "." or ".." || p.OutputName != Path.GetFileName(p.OutputName))
            throw new InvalidDataException("Expected a supported output type and a simple output name");
        var output = options.Output ?? Path.Combine(dir, "bin", target.Name, library ? p.OutputName + target.Extension : WithExtension(p.OutputName, target));
        if (options.Output != null)
        {
            if (action == "clean") throw new ArgumentException("clean does not accept -o");
            ValidateOutput(output, target);
        }
        if (options.BootDirectory == null && target.Firmware && p.BootDirectory != null)
            options = options with { BootDirectory = Path.GetFullPath(p.BootDirectory, dir) };
        if (action == "clean" && File.Exists(output)) File.Delete(output);
        if (action == "clean")
        {
            if (library)
            {
                File.Delete(Path.ChangeExtension(output, ".codemeta"));
                if (p.GenerateHeader) File.Delete(Path.ChangeExtension(output, ".h"));
                if (target.Windows) File.Delete(Path.ChangeExtension(output, ".lib"));
            }
            return output;
        }
        var entry = kernel && p.EntryPoint == "Standard" ? "kernelMain" : p.EntryPoint;
        return await Compile(p.Sources(dir), output, target, p.Optimize, entry, file, options, p.DefaultNamespace,
            p.References, kernel ? p.Exports ?? [] : p.Exports, kernel ? p.LoadAddress ?? 0x2000000UL : null, p);
    }

    public static Task<string> BuildSources(IReadOnlyList<string> files, string? destination = null, BuildOptions? options = null)
    {
        if (files.Count == 0) throw new ArgumentException("Specify at least one .code file.");
        options ??= new();
        var target = NativeTarget.Select(options.Target);
        var first = Path.GetFullPath(files[0]);
        var output = Path.GetFullPath(destination ?? Path.ChangeExtension(first, target.Extension.Length == 0 ? null : target.Extension));
        ValidateOutput(output, target);
        return Compile(files, output, target, false, null, first, options);
    }

    static string WithExtension(string name, NativeTarget target) =>
        !target.Hosted && name.EndsWith(target.Extension, StringComparison.OrdinalIgnoreCase) ? name : name + target.Extension;

    static void ValidateOutput(string output, NativeTarget target)
    {
        if (Path.GetExtension(output).ToLowerInvariant() is ".code" or ".codeproj" or ".codesln")
            throw new ArgumentException("Output cannot overwrite CODE source or configuration files.");
        if (File.Exists(output))
        {
            using var existing = File.OpenRead(output);
            using var reader = new BinaryReader(existing);
            var header = reader.ReadBytes(4);
            if (target.Microsoft ? !header.AsSpan().StartsWith("MZ"u8) : !header.AsSpan().SequenceEqual("\u007fELF"u8))
                throw new IOException($"Refusing to overwrite {output}. Choose another output with -o.");
        }

    }

    static async Task<string> Compile(IEnumerable<string> files, string output, NativeTarget target, bool optimize,
        string? mode, string context, BuildOptions options, string defaultNamespace = "main", LibraryReference[]? references = null, string[]? exports = null, ulong? kernelAddress = null, Project? project = null)
    {
        // A published compiler may itself be under the project directory.
        // Exclude both variants from recursive application discovery.
        if (options.BootDirectory != null && !target.Firmware) throw new ArgumentException("--boot-dir requires uefi-x64");
        var allLibrary = options.LibraryFiles().ToArray();
        var plan = new LinkPlan(Path.GetDirectoryName(context)!, target, references);
        var modules = new Modules(project, target, Path.GetDirectoryName(context)!, plan);
        var app = files.Where(plan.ApplicationFile).Concat(plan.Sources).Except(allLibrary, OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        bool IncludeLibrary(string path)
        {
            bool Suffix(string suffix) => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
            if (Suffix(".x64.code")) return true;
            if (Suffix(".kernel.code")) return !target.Hosted;
            if (Suffix(".uefi.code")) return target.Firmware;
            return target.Hosted && !Suffix(target.Windows ? ".linux.code" : ".windows.code");
        }
        var library = allLibrary.Where(IncludeLibrary);
        options.BeforeCompile?.Invoke(target, app.Concat(library).Concat(plan.Inputs)
            .Concat([context, output, output + ".ll", options.BootDirectory == null ? output :
                Path.Combine(options.BootDirectory, "EFI", "BOOT", "BOOTX64.EFI")]));
        static (string, string) ReadSource(string path) => (path, File.ReadAllText(path));
        var c = new Compilation(app.Select(ReadSource), mode, context, library.Select(ReadSource), defaultNamespace, target.Name, exports, modules);
        if (c.Errors.Count > 0)
        {
            var prefix = target.Hosted ? "" : target.Name + " excludes the hosted runtime and standard library." + Environment.NewLine;
            throw new InvalidDataException(prefix + string.Join(Environment.NewLine, c.Errors));
        }
        if (kernelAddress.HasValue)
        {
            var function = c.Entry.Calls.SingleOrDefault(f => f.Symbol == mode!.Split('.').Last());
            if (function == null || function.Result != Kind.Void || function.Parameters.Length != 1 ||
                function.Parameters[0].Type is not { Tag: Kind.Pointer, Element.Element.Record.Name: "Kernel.BootInfo" })
                throw new InvalidDataException($"Expected void {mode}(Pointer<Kernel.BootInfo> boot)");
            if (kernelAddress < 0x100000 || kernelAddress >= 0x100000000 || kernelAddress % 4096 != 0)
                throw new InvalidDataException("Kernel loadAddress must be page aligned in [1 MiB, 4 GiB)");
        }
        await Native.Build(c, output, target, optimize, options.EmitIr, plan, kernelAddress, mode);
        modules.Save(output);
        plan.Deploy(output);
        if (options.BootDirectory != null)
        {
            var staged = Path.GetFullPath(Path.Combine(options.BootDirectory, "EFI", "BOOT", "BOOTX64.EFI"));
            Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
            if (!string.Equals(output, staged, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                ValidateOutput(staged, target);
                File.Copy(output, staged, true);
            }
        }
        return output;
    }
}
