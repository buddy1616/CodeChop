using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CODE.Compiler;

internal record Interface(string Name, string Version, string Target, string Profile, string OutputType,
    string DefaultNamespace, string[] Exports, Dictionary<string,string> NativeExports,
    List<string> Declarations, List<string> Layout, Dictionary<string,string> Dependencies,
    bool ExportGenericTemplates, string[] Specializations, string[] TemplateDependencies,
    [property: System.Text.Json.Serialization.JsonRequired] int Format = 1,
    [property: System.Text.Json.Serialization.JsonRequired] int Abi = 2,
    [property: System.Text.Json.Serialization.JsonRequired] string Architecture = "x86_64",
    string Ownership = "borrow arguments, transfer result, shared CRT ARC", string Convention = "platform-x64")
{
    internal string Fingerprint => Modules.Hash(JsonSerializer.Serialize(this));
}
internal record Metadata(Interface Interface, Dictionary<string,string> Artifacts,
    Dictionary<string,string[]> NativeDependencies);

public sealed class Modules
{
    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    static string Digest(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    internal readonly Dictionary<string,Interface> Imports = [];
    internal readonly Dictionary<string,HashSet<string>> SystemImports = [];
    internal readonly Dictionary<string,Function> Native = [];
    internal readonly HashSet<string> Identities = [];
    internal readonly Interface? Output;
    internal bool Building => Output != null;
    internal bool Static => Output?.OutputType == "StaticLibrary";
    internal string? Header;
    internal readonly bool GenerateHeader;
    internal string Marker => "CODE_ABI2_" + Output!.Fingerprint;
    internal IEnumerable<string> Symbols => Native.Keys.Append(Marker).Concat(Boundaries.Select(f => f.Boundary!));
    internal readonly List<Function> Boundaries = [];

    static void Validate(Interface m, NativeTarget t)
    {
        if (m.Specializations == null || m.TemplateDependencies == null ||
            m.TemplateDependencies.Length > 0 && !m.ExportGenericTemplates ||
            m.Specializations.Distinct().Count() != m.Specializations.Length ||
            m.NativeExports == null || m.Layout == null || m.Declarations == null || m.Dependencies == null ||
            m.Format != 1 || m.Abi != 2 || m.Target != t.Name || m.Architecture != "x86_64" ||
            m.Profile != t.Profile.ToString() || t.Firmware || m.OutputType is not ("StaticLibrary" or "DynamicLibrary") ||
            !t.Hosted && m.OutputType != "StaticLibrary" || !Version.TryParse(m.Version, out _) ||
            string.IsNullOrEmpty(m.Name) || !Regex.IsMatch(m.Name, @"\A[A-Za-z_][A-Za-z0-9_.-]*\z") || m.Exports is not { Length: > 0 } ||
            m.Exports.Any(string.IsNullOrWhiteSpace) || m.Exports.Distinct().Count() != m.Exports.Length)
            throw new InvalidDataException("Invalid library identity, exports, version, target or incompatible metadata ABI");
    }

    internal Modules(Project? p, NativeTarget t, string dir, LinkPlan plan)
    {
        var dependencies = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var inputs = new List<string>();
        foreach (var item in p?.CompiledReferences ?? [])
        {
            string path = Path.GetFullPath(item, dir);
            if (!File.Exists(path) || !path.EndsWith(".codemeta")) throw new InvalidDataException("Missing library metadata " + path);
            var data = Project.Read<Metadata>(path);
            var m = data.Interface ?? throw new InvalidDataException("Missing library interface");
            if (m.Abi != 2) throw new InvalidDataException($"Incompatible library ABI {m.Abi} in {path}. Rebuild with ABI 2.");
            Validate(m,t);
            if (data.NativeDependencies == null || m.Declarations.Count == 0)
                throw new InvalidDataException("Incomplete library metadata " + path);
            if (!dependencies.TryAdd(m.Name, m.Fingerprint)) throw new InvalidDataException("Duplicate library " + m.Name);
            foreach (var key in m.Exports.Concat(m.TemplateDependencies))
                if (!Identities.Add(key)) throw new InvalidDataException("Duplicate imported symbol " + key);
            Imports.Add(path,m);
            bool dynamic = m.OutputType == "DynamicLibrary";
            string primary = m.Name + (dynamic ? t.Windows ? ".dll" : ".so" : t.Windows ? ".lib" : ".a");
            string link = t.Windows ? m.Name + ".lib" : primary;
            foreach (var name in new[]{primary,link}.Distinct())
            {
                var file = Path.Combine(Path.GetDirectoryName(path)!, name);
                if (!File.Exists(file)) throw new InvalidDataException("Missing library artifact " + file);
                if (data.Artifacts == null || Digest(file) != data.Artifacts.GetValueOrDefault(name))
                    throw new InvalidDataException("Library SHA-256 mismatch " + file);
                if (name == primary && File.ReadAllBytes(file).AsSpan().IndexOf(Encoding.ASCII.GetBytes("CODE_ABI2_" + m.Fingerprint)) < 0)
                    throw new InvalidDataException("Metadata does not match binary interface " + file);
                if (dynamic && name == primary) plan.Copies.Add(file);
                if (name == link) inputs.Add(file);
            }
            if (!dynamic)
                foreach (var (lib, names) in data.NativeDependencies)
                {
                    if (names == null || !Regex.IsMatch(lib, @"\A[\w.-]+\z") || names.Any(n => !Regex.IsMatch(n, @"\A\w+( DATA)?\z")))
                        throw new InvalidDataException("Invalid native dependency");
                    if (!SystemImports.ContainsKey(lib)) SystemImports.Add(lib, []);
                    SystemImports[lib].UnionWith(names);
                }
        }
        foreach (var m in Imports.Values)
            foreach (var (key,hash) in m.Dependencies)
                if (dependencies.GetValueOrDefault(key) != hash) throw new InvalidDataException("Missing or incompatible compiled dependency " + key);
        plan.Inputs.AddRange(inputs);
        if (p?.OutputType is not ("StaticLibrary" or "DynamicLibrary")) return;
        if (dependencies.ContainsKey(p.OutputName)) throw new InvalidDataException("Library references itself");
        Output = new(p.OutputName,p.Version,t.Name,t.Profile.ToString(),p.OutputType,p.DefaultNamespace,
            p.Exports ?? [],p.NativeExports ?? [],[],[],dependencies, p.ExportGenericTemplates, p.Specializations ?? [], p.TemplateDependencies ?? []);
        Validate(Output,t);
        GenerateHeader = p.GenerateHeader;
    }

    internal void Save(string output)
    {
        if (Output == null) return;
        string[] files = output.EndsWith(".dll") ? [output,Path.ChangeExtension(output,".lib")] : [output];
        Project.Save(Path.ChangeExtension(output,".codemeta"), new Metadata(Output,
            files.ToDictionary(f => Path.GetFileName(f), Digest), SystemImports.ToDictionary(k => k.Key,k => k.Value.ToArray())));
        if (Header != null) File.WriteAllText(Path.ChangeExtension(output,".h"),Header);
    }
}
