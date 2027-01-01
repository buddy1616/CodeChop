using System.Text.RegularExpressions;

namespace CODE.Compiler;

internal static class NativeTools
{
    internal static async Task<string> Inspect(string file)
    {
        var path = Path.GetFullPath(file);
        if (!File.Exists(path)) throw new FileNotFoundException("Missing native library " + path);
        var result = await Processes.Run(Environment.CurrentDirectory,Native.FindLlvmTool("llvm-readobj"),
            "--file-headers","--sections","--symbols","--dyn-symbols","--needed-libs","--version-info",
            "--coff-exports","--coff-imports","--coff-debug-directory","--coff-resources",path);
        if (result.Exit != 0 || !result.Output.Contains("Format:")) throw new InvalidDataException("Unsupported binary " + result.Output);
        return result.Output;
    }

    static async Task<HashSet<string>> Exports(string binary,NativeTarget target)
    {
        var info = await Inspect(binary);
        var arches = info.Split('\n').Where(line => line.StartsWith("Arch: ")).Select(line => line[6..].Trim()).Distinct();
        if (!arches.SequenceEqual([target.Architecture]) || info.Contains("Format: COFF") != target.Windows)
            throw new InvalidDataException("Binary does not match " + target.Name);
        var path = Path.GetFullPath(binary);
        bool archive = path.EndsWith(".a") || path.EndsWith(".lib",StringComparison.OrdinalIgnoreCase);
        if (target.Windows && !archive)
            return Regex.Matches(info,@"Export \{\s+Ordinal: \d+\s+Name: (\S+)").Select(m => m.Groups[1].Value).ToHashSet();
        var result = await Processes.Run(Environment.CurrentDirectory,Native.FindLlvmTool("llvm-nm"),
            [..(archive ? Array.Empty<string>() : new[]{"--dynamic"}),"--defined-only","--extern-only","--format=just-symbols",path]);
        if (result.Exit != 0) throw new InvalidDataException(result.Output);
        return result.Output.Split('\n').Select(s => s.Trim().Split('@')[0]).ToHashSet();
    }

    internal static string Name(string id)
    {
        if (!Regex.IsMatch(id,@"\A[A-Za-z_][A-Za-z_0-9]*\z")) throw new InvalidDataException("Unsupported native name " + id);
        for (int i=1;i<CodeParser.ID;i++)
            if (CodeParser.DefaultVocabulary.GetLiteralName(i) == "'" + id + "'") return "_" + id;
        return id;
    }

    internal static async Task Bind(string[] args)
    {
        if (args.Length == 0) throw new ArgumentException("Expected a C header or Win32 .winmd");
        string file = Path.GetFullPath(args[0]);
        string? output = null, library = null, target = null, binary = null, debug = null;
        bool windows = file.EndsWith(".winmd",StringComparison.OrdinalIgnoreCase);
        string ns = "Bindings";
        var flags = new List<string>();
        var filters = new HashSet<string>();
        for (int i=1;i<args.Length;i+=2)
        {
            if (i+1 >= args.Length) throw new ArgumentException("Expected value for " + args[i]);
            var arg = args[i+1];
            switch (args[i])
            {
                case "--library": library = arg; break;
                case "--debug": debug = Path.GetFullPath(arg); break;
                case "--binary": binary = arg; break;
                case "--namespace": ns = Name(arg); break;
                case "--target": target = arg; break;
                case "--output": output = Path.GetFullPath(arg); break;
                case "--symbol" when windows: filters.Add(arg); break;
                case "-I" or "--include" when !windows: flags.Add("-I"+Path.GetFullPath(arg)); break;
                case "-D" or "--define" when !windows: flags.Add("-D"+arg); break;
                case "--sysroot" when !windows: flags.Add("--sysroot="+Path.GetFullPath(arg)); break;
                default: throw new ArgumentException("Unknown bind option " + args[i]);
            }
        }
        if (output == null || !output.EndsWith(".code") || !File.Exists(file)) throw new ArgumentException("Specify existing input and --output file.code");
        var t = NativeTarget.Select(target ?? (windows ? "win-x64" : null));
        if (!t.Hosted || windows && !t.Windows) throw new InvalidDataException("Unsupported binding target " + t.Name);
        if (binary != null) library ??= Path.GetFileName(binary);
        if (library != null && !Regex.IsMatch(library,@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*\z")) throw new ArgumentException("Invalid library name");
        var header = new HeaderBindings(ns,t);
        var code = windows ? Win32Bindings.Generate(file,ns,filters,library) :
            header.Generate(file,library ?? throw new ArgumentException("Specify --library"),flags);
        var check = new Compilation([(output,code + "\nint bindingValidation = 0;")],"Freeball",file,targetName:t.Name);
        if (check.Errors.Count != 0) throw new InvalidDataException(string.Join(Environment.NewLine,check.Errors));
        header.Validate(check);
        if (binary != null)
        {
            var exports = await Exports(binary,t);
            foreach (var name in check.BindingSymbols())
                if (!exports.Contains(name)) throw new InvalidDataException("Missing binary export " + name);
        }
        if (debug != null)
        {
            var dump = await Processes.Run(Environment.CurrentDirectory,Native.FindLlvmTool("llvm-dwarfdump"),"--debug-info",debug);
            if (dump.Exit != 0 || !dump.Output.Contains("DW_TAG_compile_unit"))
                throw new InvalidDataException("Expected DWARF debug information in " + debug);
            var names = Regex.Matches(dump.Output,"DW_AT_(?:linkage_)?name\\s+\\(\"([^\"]+)\"\\)")
                .Select(m => m.Groups[1].Value).ToHashSet();
            foreach (var name in check.BindingSymbols())
                if (!names.Contains(name)) throw new InvalidDataException("Missing DWARF name " + name);
        }
        Packages.Atomic(output,code);
        Console.WriteLine(output);
    }
}

public sealed partial class Compilation
{
    internal IEnumerable<string> BindingSymbols() => groups.Values.SelectMany(group => group)
        .Where(f => f.Import != null).Select(f => f.Import!.Export).Distinct();
    internal NativeRecord BindingLayout(string name) => records[name];
}
