using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Node = CODE.Compiler.ProjectGraph.Node;

namespace CODE.Compiler;

public record PackageReference(string Id, string Version, string? Source = null);
internal record PackageOptions(string? Target = null, string? Output = null, bool Offline = false,
    bool Locked = false, bool Update = false);
internal record Requirement(string Id, string Version, string Library, string Fingerprint);
internal record Manifest(string Id, string Version, string Target, int Abi, string Library, string Fingerprint,
    Requirement[] Dependencies, SortedDictionary<string,string> Files, string? Description, int Format = 1)
{
    internal string Filename => $"{Id}.{Version}.{Target}.codepkg";
}
internal record Entry(Manifest Manifest, string Sha256);
internal record Locked(Manifest Manifest, string Sha256, string Source, string Origin);
internal record PackageLock(SortedDictionary<string,Locked[]> Targets);

internal static partial class Packages
{
    internal static string Id(string value)
    {
        if (value is not { Length: > 0 and <= 100 } || !Regex.IsMatch(value, @"\A[A-Za-z0-9]+(?:[._-][A-Za-z0-9]+)*\z",RegexOptions.NonBacktracking))
            throw new InvalidDataException("Invalid package ID " + value);
        return Safe(value).ToLowerInvariant();
    }

    internal static Version Number(string text)
    {
        if (!Version.TryParse(text,out var v) || v.Build < 0 || v.Revision >= 0 || v.ToString() != text)
            throw new InvalidDataException("Expected numeric major.minor.patch version, got " + text);
        return v;
    }

    internal static Predicate<Version> Range(string text)
    {
        if (!text.StartsWith(">=",StringComparison.Ordinal)) return Number(text).Equals;
        var parts = text[2..].Split(" <",StringSplitOptions.None);
        var min = Number(parts[0]);
        var max = parts.Length > 1 ? Number(parts[1]) : null;
        if (parts.Length > 2 || max != null && max <= min) throw new InvalidDataException("Invalid version range " + text);
        return version => version >= min && (max == null || version < max);
    }

    internal static string Json<T>(T data) => JsonSerializer.Serialize(data,Project.Json);
    internal static void Atomic(string file, string content)
    {
        var temp = file + "." + Guid.NewGuid().ToString("N");
        try { File.WriteAllText(temp,content); File.Move(temp,file,true); }
        finally { File.Delete(temp); }
    }

    internal static void Pack(Node node, string? output)
    {
        var p = node.Config;
        var id = Id(p.PackageId ?? p.OutputName);
        Number(p.Version);
        var meta = Project.Read<Metadata>(node.Metadata);
        var folder = Path.GetDirectoryName(node.Metadata)!;
        var providers = node.Closure.Select(d => (Name:d.Config.OutputName, Id:Id(d.Config.PackageId ?? d.Config.OutputName)))
            .Concat(node.Closure.Append(node).SelectMany(d => d.Packages).Select(x => (Name:x.Manifest.Library, Id:x.Manifest.Id)))
            .Distinct().ToDictionary(x => x.Name,x => x.Id);
        var dependencies = meta.Interface.Dependencies.OrderBy(x => x.Key,StringComparer.Ordinal).Select(pair =>
        {
            if (!providers.TryGetValue(pair.Key,out var provider))
                throw new InvalidDataException($"Unpackaged dependency {pair.Key}. Use a package or project reference.");
            var data = node.Imports.Select(Project.Read<Metadata>).Single(m => m.Interface.Name == pair.Key);
            return new Requirement(provider,data.Interface.Version,pair.Key,pair.Value);
        }).ToArray();
        var inputs = new SortedDictionary<string,string>(StringComparer.Ordinal);
        foreach (var name in BinaryFiles(meta).Keys.Append(Path.GetFileName(node.Metadata)))
            inputs.Add(Safe(name),Path.Combine(folder,name));
        foreach (var file in p.PackageFiles ?? [])
        {
            var path = Path.GetFullPath(file,node.Dir);
            if (!ProjectGraph.Inside(path,node.Dir)) throw new InvalidDataException("Package file outside project " + file);
            inputs.Add("extra-" + Safe(Path.GetFileName(path)) + (path.EndsWith(".code",StringComparison.OrdinalIgnoreCase) ? ".txt" : ""),path);
        }
        var hashes = new SortedDictionary<string,string>(StringComparer.Ordinal);
        foreach (var (name,path) in inputs) hashes.Add(name,Modules.Digest(path));
        var manifest = new Manifest(id,p.Version,node.Target,3,p.OutputName,meta.Interface.Fingerprint,dependencies,hashes,p.Description);
        var destination = Directory.CreateDirectory(output ?? folder).FullName;
        var fileName = Path.Combine(destination,manifest.Filename);
        var temp = fileName + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var archive = ZipFile.Open(temp,ZipArchiveMode.Create))
            {
                void Add(string name, Stream stream)
                {
                    var item = archive.CreateEntry(name);
                    item.LastWriteTime = new DateTimeOffset(2000,1,1,0,0,0,TimeSpan.Zero);
                    using var writer = item.Open();
                    stream.CopyTo(writer);
                }
                Add("manifest.json",new MemoryStream(Encoding.UTF8.GetBytes(Json(manifest))));
                foreach (var (name,path) in inputs)
                {
                    using var stream = File.OpenRead(path);
                    Add(name,stream);
                }
            }
            Inspect(temp);
            File.Move(temp,fileName,true);
            Console.WriteLine($"[Packed] {node.File} -> {fileName}");
        }
        finally { File.Delete(temp); }
    }

    static Dictionary<string,string> BinaryFiles(Metadata data) =>
        data.Artifacts.Concat(data.RuntimeFiles ?? []).Concat(data.LinkFiles ?? [])
            .GroupBy(x => x.Key).ToDictionary(g => g.Key,g => g.Select(x => x.Value).Distinct().Single());

    static string Safe(string name)
    {
        if (name is not { Length: > 0 and <= 200 } || !Regex.IsMatch(name,@"\A[A-Za-z0-9_][A-Za-z0-9_.+-]*\z") ||
            name.EndsWith('.') || Regex.IsMatch(name,@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)",RegexOptions.IgnoreCase))
            throw new InvalidDataException("Unsafe package filename " + name);
        return name;
    }

    internal const long Limit = 256L << 20;
    internal static void Copy(Stream input, string path, long limit)
    {
        using var output = new FileStream(path,FileMode.CreateNew);
        byte[] buffer = new byte[81920];
        int n;
        while ((n = input.Read(buffer)) > 0)
        {
            if ((limit -= n) < 0) throw new InvalidDataException("Package size limit exceeded");
            output.Write(buffer,0,n);
        }
    }

    internal static Manifest Inspect(string archive)
    {
        var dir = Directory.CreateTempSubdirectory("codepkg-");
        try { return Extract(archive,dir.FullName); }
        finally { dir.Delete(true); }
    }

    internal static Manifest Extract(string archive,string folder)
    {
        if (new FileInfo(archive).Length > Limit) throw new InvalidDataException("Archive too large");
        using var zip = ZipFile.OpenRead(archive);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long remaining = Limit;
        foreach (var entry in zip.Entries)
        {
            var name = Safe(entry.FullName);
            if (name == "manifest.json" && entry.Length > 4 << 20) throw new InvalidDataException("Package manifest too large");
            if (name.EndsWith(".code",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unsafe source entry " + name);
            int kind = (entry.ExternalAttributes >> 16) & 0xf000;
            if (kind is not (0 or 0x8000) || !names.Add(name) || names.Count > 512 || (remaining -= entry.Length) < 0)
                throw new InvalidDataException("Unsafe, duplicate or excessive archive entries");
            using var stream = entry.Open();
            var path = Path.Combine(folder,name);
            Copy(stream,path,entry.Length);
            if (new FileInfo(path).Length != entry.Length) throw new InvalidDataException("Truncated entry " + name);
        }
        var m = Project.Read<Manifest>(Path.Combine(folder,"manifest.json"));
        if (names.Count != m.Files.Count + 1) throw new InvalidDataException("Unlisted package files");
        Verify(folder,m);
        return m;
    }

    internal static void Check(Manifest m)
    {
        Number(m.Version);
        Safe(m.Library);
        Safe(m.Filename);
        if (m.Format != 1 || Id(m.Id) != m.Id || m.Abi != 3 || m.Dependencies.Length > 512 ||
            m.Dependencies.DistinctBy(d => d.Id).Count() != m.Dependencies.Length)
            throw new InvalidDataException("Invalid package identity, dependencies, format or ABI " + m.Id);
        foreach (var dep in m.Dependencies)
        {
            Number(dep.Version);
            if (Id(dep.Id) != dep.Id || dep.Id == m.Id) throw new InvalidDataException("Invalid dependency " + dep.Id);
        }
    }

    internal static void Verify(string folder,Manifest m)
    {
        Check(m);
        if (new DirectoryInfo(folder).LinkTarget != null || new FileInfo(Path.Combine(folder,"manifest.json")).LinkTarget != null ||
            Directory.EnumerateFileSystemEntries(folder).Count() != m.Files.Count + 1)
            throw new InvalidDataException("Invalid package cache file set");
        foreach (var (name,hash) in m.Files)
        {
            var file = new FileInfo(Path.Combine(folder,Safe(name)));
            if (!file.Exists || file.LinkTarget != null || Modules.Digest(file.FullName) != hash)
                throw new InvalidDataException("Package artifact SHA-256 mismatch " + name);
        }
        string metadata = m.Library + ".codemeta";
        if (!m.Files.ContainsKey(metadata)) throw new InvalidDataException("Missing package metadata");
        var data = Project.Read<Metadata>(Path.Combine(folder,metadata));
        var api = data.Interface;
        var target = NativeTarget.Select(m.Target);
        Modules.Validate(api,target);
        if (api.Name != m.Library || api.Version != m.Version || api.Fingerprint != m.Fingerprint ||
            m.Dependencies.DistinctBy(d => d.Library).Count() != m.Dependencies.Length || api.Dependencies.Count != m.Dependencies.Length ||
            m.Dependencies.Any(d => api.Dependencies.GetValueOrDefault(d.Library) != d.Fingerprint))
            throw new InvalidDataException("Package interface mismatch " + m.Id);
        var binaries = BinaryFiles(data);
        if (m.Files.Keys.Any(name => name != metadata && !binaries.ContainsKey(name) && !name.StartsWith("extra-",StringComparison.Ordinal)))
            throw new InvalidDataException("Unexpected package artifact");
        foreach (var (name,hash) in binaries)
            if (!m.Files.TryGetValue(name,out var expected) || expected != hash) throw new InvalidDataException("Missing or invalid package artifact " + name);
        if (data.RuntimeFiles?.Count > 0)
            _ = new LinkPlan(folder,target,[new LibraryReference(Deploy:data.RuntimeFiles.Keys.ToArray())]);
        bool dynamic = api.OutputType == "DynamicLibrary";
        var primary = api.Name + (dynamic ? target.Windows ? ".dll" : ".so" : target.Windows ? ".lib" : ".a");
        if (!data.Artifacts.ContainsKey(primary) || target.Windows && !data.Artifacts.ContainsKey(api.Name + ".lib") ||
            File.ReadAllBytes(Path.Combine(folder,primary)).AsSpan().IndexOf(Encoding.ASCII.GetBytes("CODE_ABI3_" + api.Fingerprint)) < 0)
            throw new InvalidDataException("Invalid package binary " + primary);
    }
}
