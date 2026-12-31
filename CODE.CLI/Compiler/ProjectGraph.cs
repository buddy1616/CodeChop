using System.Text.Json;
using System.Text.Json.Serialization;

namespace CODE.Compiler;

[JsonConverter(typeof(DependencyConverter))]
public record Dependency(string Path, string? Version = null)
{
    public static implicit operator Dependency(string path) => new(path);

    internal void Check(string owner, string actual)
    {
        if (Version != null && (!System.Version.TryParse(Version, out var wanted) ||
            !System.Version.TryParse(actual, out var found) || wanted != found))
            throw new InvalidDataException($"{owner} requires {Path} version {Version}, detected {actual}");
    }
}

sealed class DependencyConverter : JsonConverter<Dependency>
{
    record Details(string Path, string? Version);
    public override Dependency Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return new(reader.GetString()!);
        var d = JsonSerializer.Deserialize<Details>(ref reader, options) ?? throw new JsonException("Invalid reference");
        return new(d.Path, d.Version);
    }
    public override void Write(Utf8JsonWriter writer, Dependency value, JsonSerializerOptions options)
    {
        if (value.Version == null) writer.WriteStringValue(value.Path);
        else JsonSerializer.Serialize(writer, new Details(value.Path, value.Version), options);
    }
}

// Plan the complete solution before allowing any compiler or linker invocation.
sealed class ProjectGraph(string action, BuildOptions options)
{
    internal static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    internal static bool Inside(string path, string dir) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(dir) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal sealed class Node(string path, Project project, string target)
    {
        internal readonly string File = path, Dir = Path.GetDirectoryName(path)!, Target = target;
        internal Project Config = project;
        internal Locked[] Packages = [];
        internal readonly List<Node> Children = [];
        internal string[] Imports = [];
        internal readonly HashSet<Node> Closure = [];
        internal string Metadata => Path.Combine(Dir, "bin", Target, Config.OutputName + ".codemeta");
        internal string Label => $"{Config.OutputName} {Config.Version} ({Target}, {Config.OutputType})";
    }

    readonly Dictionary<string,Node> nodes = new(Paths);
    readonly Dictionary<string,Project> configs = new(Paths);
    readonly List<Node> order = [];
    readonly List<string> visiting = [];
    readonly Dictionary<string,string> destinations = new(Paths);

    Project Load(string file)
    {
        if (!file.EndsWith(".codeproj")) throw new InvalidDataException("Expected a .codeproj reference: " + file);
        if (!File.Exists(file)) throw new InvalidDataException("Missing project " + file);
        if (!configs.TryGetValue(file, out var config)) configs[file] = config = Project.Read<Project>(file);
        return config;
    }

    Node Visit(string file, string? inherited = null)
    {
        if (visiting.Contains(file, Paths))
            throw new InvalidDataException("Circular dependency: " + string.Join(" -> ", visiting.Append(file)));
        var p = Load(file);
        if (inherited != null && p.Target != null && p.Target != inherited)
            throw new InvalidDataException($"{visiting.Last()} requires target {inherited}, but {file} declares {p.Target}");
        var target = NativeTarget.Select(inherited ?? options.Target ?? p.Target);
        var key = target.Name + "|" + file;
        if (nodes.TryGetValue(key, out var existing)) return existing;
        if (p.OutputType is "StaticLibrary" or "DynamicLibrary" &&
            (target.Firmware || !target.Hosted && p.OutputType == "DynamicLibrary"))
            throw new InvalidDataException($"Unsupported {p.OutputType} target {target.Name} for {file}");
        if (string.IsNullOrWhiteSpace(p.OutputName) || p.OutputName != Path.GetFileName(p.OutputName) || p.OutputName is "." or "..")
            throw new InvalidDataException("Invalid output name in " + file);
        var n = nodes[key] = new Node(file,p,target.Name);
        if (!destinations.TryAdd(n.Metadata,file))
            throw new InvalidDataException($"Conflicting outputs for {file} and {destinations[n.Metadata]}");
        visiting.Add(file);
        foreach (var reference in p.ProjectReferences ?? [])
        {
            if (string.IsNullOrWhiteSpace(reference?.Path)) throw new InvalidDataException("Invalid project reference in " + file);
            string child = Path.GetFullPath(reference.Path, n.Dir);
            var config = Load(child);
            if (config.OutputType is not ("StaticLibrary" or "DynamicLibrary"))
                throw new InvalidDataException($"Invalid reference from {file} to {child}: expected a library, found {config.OutputType}");
            reference.Check(file,config.Version);
            var dep = Visit(child,n.Target);
            if (!n.Children.Contains(dep)) n.Children.Add(dep);
            n.Closure.UnionWith(dep.Closure);
            n.Closure.Add(dep);
        }
        visiting.RemoveAt(visiting.Count - 1);
        var names = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dep in n.Closure.Append(n).Where(d => d.Config.OutputType is "StaticLibrary" or "DynamicLibrary"))
            if (!names.TryAdd(dep.Config.OutputName,dep.File))
                throw new InvalidDataException($"Conflicting library identity {dep.Config.OutputName}: {names[dep.Config.OutputName]} and {dep.File}");
        order.Add(n);
        return n;
    }

    internal async Task<string> Build(string file)
    {
        var dir = Path.GetDirectoryName(file)!;
        var roots = new[]{file};
        string startup = file;
        if (file.EndsWith(".codesln"))
        {
            var sln = Project.Read<Solution>(file);
            roots = sln.Projects.Select(p => Path.GetFullPath(p,dir)).Distinct(Paths).ToArray();
            startup = Path.GetFullPath(sln.StartupProject,dir);
            if (!roots.Contains(startup,Paths)) throw new InvalidDataException("Invalid startup project");
        }
        // Explicit solution entries can also be dependencies. Visit consumers
        // first so an unpinned library is built only for the requested targets.
        var referenced = new HashSet<string>(Paths);
        void Discover(string file)
        {
            foreach (var item in Load(file).ProjectReferences ?? [])
            {
                if (string.IsNullOrWhiteSpace(item?.Path)) throw new InvalidDataException("Invalid project reference in " + file);
                var child = Path.GetFullPath(item.Path,Path.GetDirectoryName(file)!);
                if (referenced.Add(child)) Discover(child);
            }
        }
        foreach (var root in roots) Discover(root);
        var selected = Visit(startup);
        if (action == "run") NativeTarget.Select(selected.Target, true);
        foreach (var root in roots.Where(r => !referenced.Contains(r))) Visit(root);
        foreach (var root in roots)
            if (!order.Any(n => Paths.Equals(n.File,root))) Visit(root);

        bool Library(Node n) => n.Config.OutputType is "StaticLibrary" or "DynamicLibrary";
        if (action == "pack")
        {
            order.RemoveAll(n => !Library(n));
            if (order.Count == 0) throw new InvalidDataException("Pack requires a library project");
            var duplicate = order.GroupBy(n => (Id:Packages.Id(n.Config.PackageId ?? n.Config.OutputName),n.Target))
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicate != null) throw new InvalidDataException("Duplicate package identity " + duplicate.Key.Id);
        }
        if (action != "clean")
            foreach (var group in order.GroupBy(n => n.Target))
                new PackageResolver(group.Key, options.Packages, action == "restore").Resolve(group.ToArray());
        foreach (var node in order)
        {
            var graph = node.Closure.Append(node).ToArray();
            var libraries = graph.Where(Library).Select(n => n.Config.OutputName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in graph.SelectMany(n => n.Packages))
                if (libraries.Contains(item.Manifest.Library))
                    throw new InvalidDataException($"Duplicate library identity {item.Manifest.Library} from project and package {item.Manifest.Id}");
        }
        if (action == "restore") return "";

        if (action == "dependencies")
        {
            var shown = new HashSet<Node>();
            void Show(Node n, string indent)
            {
                options.Status?.Invoke(indent + "[Project] " + n.Label);
                if (!shown.Add(n)) return;
                foreach (var pkg in n.Packages)
                    options.Status?.Invoke($"{indent}  [Package] {pkg.Manifest.Id} {pkg.Manifest.Version} ({pkg.Source})");
                foreach (var child in n.Children) Show(child,indent + "  ");
                if (n.Config.CompiledReferences?.Length > 0)
                {
                    var target = NativeTarget.Select(n.Target);
                    var plan = new LinkPlan(n.Dir,target,n.Config.References);
                    var available = n.Closure.Select(d => d.Metadata).Where(File.Exists)
                        .Select(path => new Dependency(path));
                    var inspect = n.Config with { CompiledReferences = [..n.Config.CompiledReferences, ..available] };
                    var modules = new Modules(inspect,target,n.Dir,plan);
                    foreach (var m in modules.Imports.Values.Where(m => !n.Closure.Any(d => d.Config.OutputName == m.Name)))
                        options.Status?.Invoke($"{indent}  [Precompiled] {m.Name} {m.Version} ({m.Target}, {m.OutputType}) -> {string.Join(", ",m.Dependencies.Keys)}");
                }
            }
            foreach (var root in order.AsEnumerable().Reverse()) if (!shown.Contains(root)) Show(root,"");
            return "";
        }

        string result = "";
        foreach (var n in order)
        {
            var settings = options with { PackageFingerprint = Modules.Hash(JsonSerializer.Serialize(
                n.Closure.Append(n).SelectMany(d => d.Packages).DistinctBy(p => p.Manifest.Id).OrderBy(p => p.Manifest.Id,StringComparer.Ordinal))),
                Resolved = refs => n.Imports = refs, Target = n.Target, Output = n == selected ? options.Output : null,
                BootDirectory = n == selected ? options.BootDirectory : null };
            try
            {
                var inherited = n.Children.SelectMany(d => d.Imports.Append(d.Metadata))
                    .Distinct(Paths).Select(path => new Dependency(path));
                var config = n.Config with { CompiledReferences = [..n.Config.CompiledReferences ?? [], ..inherited] };
                var nested = n.Closure.Select(d => d.Dir).Where(d => Inside(d,n.Dir)).ToArray();
                var output = await config.BuildNode(n.File, n != selected && action == "run" ? "build" : action, settings, nested);
                if (action == "pack") Packages.Pack(n, options.Packages.Output);
                if (n == selected) result = output;
            }
            catch (Exception e)
            {
                string blocked = string.Concat(order.Where(x => x.Closure.Contains(n)).Select(x => $"\n[Blocked] {x.File}"));
                throw new InvalidDataException($"[Failed] {n.File} ({n.Target}) {e.Message}{blocked}", e);
            }
        }
        return result;
    }
}
