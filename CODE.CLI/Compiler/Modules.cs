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
    [property: System.Text.Json.Serialization.JsonRequired] int Abi = 3,
    [property: System.Text.Json.Serialization.JsonRequired] string Architecture = "x86_64",
    string Ownership = "borrow arguments, transfer result, shared CRT ARC", string Convention = "platform-x64")
{
    internal string Fingerprint => Modules.Hash(JsonSerializer.Serialize(this));
}
internal record Metadata(Interface Interface, Dictionary<string,string> Artifacts,
    Dictionary<string,string[]> NativeDependencies, string[]? Embedded = null,
    Dictionary<string,string>? RuntimeFiles = null, Dictionary<string,string>? LinkFiles = null);

public sealed class Modules
{
    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    internal static string Digest(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    internal readonly Dictionary<string,Interface> Imports = new(ProjectGraph.Paths);
    internal readonly List<string> Artifacts = [];
    internal readonly Dictionary<string,string> Embedded = new(StringComparer.OrdinalIgnoreCase);
    internal readonly HashSet<string> Forwarded = [];
    readonly Dictionary<string,string> linkFiles = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> runtimeFiles = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string,HashSet<string>> SystemImports = [];
    internal readonly Dictionary<string,Function> Native = [];
    internal readonly HashSet<string> Identities = [];
    internal readonly Interface? Output;
    internal bool Building => Output != null;
    internal bool Static => Output?.OutputType == "StaticLibrary";
    internal string? Header;
    internal readonly bool GenerateHeader;
    internal string Marker => "CODE_ABI3_" + Output!.Fingerprint;
    internal IEnumerable<string> Symbols => Native.Keys.Concat(Forwarded).Append(Marker).Concat(Boundaries.Select(f => f.Boundary!));
    internal readonly List<Function> Boundaries = [];

    internal static void Validate(Interface m, NativeTarget t)
    {
        if (m.Specializations == null || m.TemplateDependencies == null ||
            m.TemplateDependencies.Length > 0 && !m.ExportGenericTemplates ||
            m.Specializations.Distinct().Count() != m.Specializations.Length ||
            m.NativeExports == null || m.Layout == null || m.Declarations == null || m.Dependencies == null ||
            m.Format != 1 || m.Abi != 3 || m.Target != t.Name || m.Architecture != t.Architecture || m.Convention != (t.Arm ? "aapcs64" : "platform-x64") ||
            m.Profile != t.Profile.ToString() || t.Firmware || m.OutputType is not ("StaticLibrary" or "DynamicLibrary") ||
            !t.Hosted && m.OutputType != "StaticLibrary" || !Version.TryParse(m.Version, out _) ||
            string.IsNullOrEmpty(m.Name) || !Regex.IsMatch(m.Name, @"\A[A-Za-z_][A-Za-z0-9_.-]*\z") || m.Exports is not { Length: > 0 } ||
            m.Exports.Any(string.IsNullOrWhiteSpace) || m.Exports.Distinct().Count() != m.Exports.Length)
            throw new InvalidDataException("Invalid library identity, exports, version, target or incompatible metadata ABI");
    }

    internal Modules(Project? p, NativeTarget t, string dir, LinkPlan plan)
    {
        var dependencies = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var inputs = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var folders = (p?.LibrarySearchPaths ?? []).Select(d => Path.GetFullPath(d,dir)).Concat(plan.Paths).Distinct(ProjectGraph.Paths).ToArray();
        var files = new Dictionary<string,(string Path, Metadata Data)>(StringComparer.OrdinalIgnoreCase);
        var visiting = new List<string>();
        string Resolve(string folder, string name, string kind)
        {
            if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name is "." or "..")
                throw new InvalidDataException("Invalid " + kind + " " + name);
            return folders.Prepend(folder).Select(d => Path.Combine(d,name)).FirstOrDefault(File.Exists)
                ?? throw new InvalidDataException($"Missing {kind} {name} required in {folder}");
        }
        void Register(string path, Dependency? request)
        {
            if (!path.EndsWith(".codemeta") || !File.Exists(path)) throw new InvalidDataException("Missing library metadata " + path);
            var data = Project.Read<Metadata>(path);
            var m = data.Interface ?? throw new InvalidDataException("Missing library interface " + path);
            if (m.Abi != 3) throw new InvalidDataException($"Incompatible library ABI {m.Abi} in {path}. Rebuild with ABI 3.");
            if (m.Target != t.Name) throw new InvalidDataException($"Incompatible target {m.Target} in {path}, expected {t.Name}");
            Validate(m,t);
            request?.Check($"{p?.OutputName} ({dir})",m.Version);
            if (data.NativeDependencies == null || data.Artifacts == null || m.Declarations.Count == 0)
                throw new InvalidDataException("Incomplete library metadata " + path);
            if (files.TryGetValue(m.Name,out var prior))
            {
                if (prior.Data.Interface.Fingerprint != m.Fingerprint || Digest(prior.Path) != Digest(path))
                    throw new InvalidDataException($"Conflicting library identity {m.Name} in {prior.Path} and {path}");
                return;
            }
            files.Add(m.Name,(path,data));
        }
        foreach (var item in p?.CompiledReferences ?? [])
        {
            if (string.IsNullOrWhiteSpace(item?.Path)) throw new InvalidDataException("Invalid compiled reference");
            Register(Path.GetFullPath(item.Path,dir),item);
        }
        void Visit(string name)
        {
            var (path,data) = files[name];
            var m = data.Interface;
            if (Imports.ContainsKey(path)) return;
            if (visiting.Contains(name,StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("Circular compiled dependency: " + string.Join(" -> ",visiting.Append(name)));
            visiting.Add(name);
            var folder = Path.GetDirectoryName(path)!;
            foreach (var (key,hash) in m.Dependencies)
            {
                if (!files.ContainsKey(key)) Register(Resolve(folder,key+".codemeta","library metadata"),null);
                if (!files.TryGetValue(key,out var dep) || dep.Data.Interface.Fingerprint != hash)
                    throw new InvalidDataException($"Incompatible compiled dependency {key} required by {path}");
                Visit(key);
            }
            visiting.RemoveAt(visiting.Count-1);
            foreach (var member in data.Embedded ?? [])
            {
                if (m.OutputType != "DynamicLibrary" || !m.Dependencies.ContainsKey(member) || files[member].Data.Interface.OutputType != "StaticLibrary")
                    throw new InvalidDataException($"Invalid embedded dependency {member} in {path}");
                if (!Embedded.TryAdd(member,name))
                    throw new InvalidDataException($"Static library {member} embedded by both {Embedded[member]} and {name}");
            }
            if (data.Embedded == null && m.OutputType == "DynamicLibrary" &&
                m.Dependencies.Keys.Any(k => files[k].Data.Interface.OutputType == "StaticLibrary"))
                throw new InvalidDataException($"Rebuild {name} to identify its embedded static dependencies");
            foreach (var (native,digest) in data.LinkFiles ?? [])
            {
                var dependency = Resolve(folder,native,"native link dependency");
                if (Digest(dependency) != digest) throw new InvalidDataException("Native link SHA-256 mismatch " + dependency);
                plan.NativeFiles.Add(dependency);
                plan.Paths.Add(Path.GetDirectoryName(dependency)!);
                plan.Libraries.Add(native);
            }
            foreach (var (native,digest) in data.RuntimeFiles ?? [])
            {
                string dependency = Resolve(folder,native,"native runtime dependency");
                if (Digest(dependency) != digest) throw new InvalidDataException("Native runtime SHA-256 mismatch " + dependency);
                plan.Copies.Add(dependency);
            }
            if (!dependencies.TryAdd(m.Name, m.Fingerprint)) throw new InvalidDataException("Duplicate library " + m.Name);
            foreach (var key in m.Exports.Concat(m.TemplateDependencies))
                if (!Identities.Add(key)) throw new InvalidDataException($"Duplicate imported symbol {key} in {path}");
            Imports.Add(path,m);
            bool dynamic = m.OutputType == "DynamicLibrary";
            string primary = m.Name + (dynamic ? t.Windows ? ".dll" : ".so" : t.Windows ? ".lib" : ".a");
            string link = t.Windows ? m.Name + ".lib" : primary;
            foreach (var artifact in new[]{primary,link}.Distinct())
            {
                var file = Resolve(folder,artifact,"library artifact");
                Artifacts.Add(file);
                if (!File.Exists(file)) throw new InvalidDataException("Missing library artifact " + file);
                if (data.Artifacts == null || Digest(file) != data.Artifacts.GetValueOrDefault(artifact))
                    throw new InvalidDataException("Library SHA-256 mismatch " + file);
                if (artifact == primary && File.ReadAllBytes(file).AsSpan().IndexOf(Encoding.ASCII.GetBytes("CODE_ABI3_" + m.Fingerprint)) < 0)
                    throw new InvalidDataException("Metadata does not match binary interface " + file);
                if (dynamic && artifact == primary) plan.Copies.Add(file);
                if (artifact == link) inputs.Add(m.Name,file);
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
        foreach (var key in files.Keys.ToArray()) Visit(key);
        foreach (var (key,input) in inputs)
        {
            if (Embedded.ContainsKey(key)) continue;
            var dep = files[key].Data.Interface;
            if (p?.OutputType == "DynamicLibrary" && dep.OutputType == "StaticLibrary")
            {
                Embedded.Add(key,p.OutputName);
                plan.Whole.Add(input);
                Forwarded.UnionWith(dep.NativeExports.Values);
            }
            else plan.Inputs.Add(input);
        }
        foreach (var group in plan.NativeFiles.GroupBy(f => Path.GetFileName(f),StringComparer.OrdinalIgnoreCase))
        {
            var hashes = group.Select(Digest).Distinct().ToArray();
            if (hashes.Length != 1) throw new InvalidDataException("Conflicting native libraries " + group.Key);
            if (p?.OutputType == "StaticLibrary")
            {
                linkFiles[group.Key] = hashes[0];
                plan.Copies.Add(group.First());
            }
        }
        foreach (var group in plan.Copies.GroupBy(f => Path.GetFileName(f),StringComparer.OrdinalIgnoreCase).ToArray())
        {
            var hashes = group.Select(Digest).Distinct().ToArray();
            if (hashes.Length != 1) throw new InvalidDataException("Conflicting runtime files " + group.Key);
            if (!Artifacts.Contains(group.First(),ProjectGraph.Paths)) runtimeFiles[group.Key] = hashes[0];
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        plan.Copies.RemoveAll(f => !seen.Add(Path.GetFileName(f)));
        if (p?.OutputType is not ("StaticLibrary" or "DynamicLibrary")) return;
        if (dependencies.ContainsKey(p.OutputName)) throw new InvalidDataException("Library references itself");
        Output = new(p.OutputName,p.Version,t.Name,t.Profile.ToString(),p.OutputType,p.DefaultNamespace,
            p.Exports ?? [],p.NativeExports ?? [],[],[],dependencies, p.ExportGenericTemplates, p.Specializations ?? [], p.TemplateDependencies ?? [],
            Architecture:t.Architecture, Convention:t.Arm ? "aapcs64" : "platform-x64");
        Validate(Output,t);
        GenerateHeader = p.GenerateHeader;
    }

    internal void Save(string output)
    {
        if (Output == null) return;
        string[] files = output.EndsWith(".dll") ? [output,Path.ChangeExtension(output,".lib")] : [output];
        Project.Save(Path.ChangeExtension(output,".codemeta"), new Metadata(Output,
            files.ToDictionary(f => Path.GetFileName(f), Digest), SystemImports.ToDictionary(k => k.Key,k => k.Value.ToArray()),
            Embedded.Where(x => x.Value == Output.Name).Select(x => x.Key).ToArray(), runtimeFiles, linkFiles));
        if (Header != null) File.WriteAllText(Path.ChangeExtension(output,".h"),Header);
    }
}
