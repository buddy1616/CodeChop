using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using static CODE.Compiler.Packages;

namespace CODE.Compiler;

internal sealed class PackageRepository
{
    internal readonly string Name, Origin, Location;
    readonly Uri? remote;
    static readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false });
    Entry[]? entries;

    internal PackageRepository(string dir,string name,string origin)
    {
        Name = name;
        if (origin.Contains("://"))
        {
            var uri = new Uri(origin,UriKind.Absolute);
            if (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.Host is "localhost" or "127.0.0.1" or "[::1]") ||
                uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "")
                throw new InvalidDataException("Use HTTPS without credentials, query or fragment, or HTTP localhost");
            Origin = Location = uri.AbsoluteUri.TrimEnd('/');
            remote = new Uri(Location + "/");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(origin)) throw new InvalidDataException("Empty package repository");
            Location = Path.GetFullPath(origin,dir);
            Origin = Path.IsPathRooted(origin) ? "local:" + name : origin.Replace('\\','/');
        }
    }

    internal static Dictionary<string,PackageRepository> Sources(Project p,string dir) =>
        (p.PackageSources ?? []).ToDictionary(x => x.Key,x => new PackageRepository(dir,x.Key,x.Value));

    void Fetch(string name,string destination,long limit)
    {
        if (remote == null)
        {
            using var input = File.OpenRead(Path.Combine(Location,name));
            Copy(input,destination,limit);
            return;
        }
        using var response = client.GetAsync(new Uri(remote,name),HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        using var body = response.Content.ReadAsStream();
        Copy(body,destination,limit);
    }

    internal Entry[] Index(bool offline)
    {
        if (entries != null) return entries;
        if (remote != null && offline) return [];
        if (remote == null && !File.Exists(Path.Combine(Location,"index.json"))) return [];
        var temp = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        try
        {
            Fetch("index.json",temp,16 << 20);
            var items = Project.Read<Entry[]>(temp);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items)
                if (!names.Add(item.Manifest.Filename)) throw new InvalidDataException("Duplicate package identity " + item.Manifest.Id);
            return entries = items;
        }
        finally { File.Delete(temp); }
    }

    internal void Publish(string file)
    {
        if (remote != null) throw new InvalidDataException("Publish to a local directory only");
        Directory.CreateDirectory(Location);
        using var gate = new FileStream(Path.Combine(Location,".publish.lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        var temp = Path.Combine(Location,Guid.NewGuid().ToString("N"));
        try
        {
            using (var stream = File.OpenRead(file)) Copy(stream,temp,Limit);
            var m = Inspect(temp);
            var digest = Modules.Digest(temp);
            var index = Index(false);
            var existing = index.SingleOrDefault(e => e.Manifest.Filename == m.Filename);
            var archive = Path.Combine(Location,m.Filename);
            if (existing != null && existing.Sha256 != digest || File.Exists(archive) && Modules.Digest(archive) != digest)
                throw new InvalidDataException("Immutable package already published " + m.Filename);
            if (!File.Exists(archive)) File.Move(temp,archive);
            if (existing == null)
                Atomic(Path.Combine(Location,"index.json"),Json(index.Append(new Entry(m,digest)).OrderBy(e => e.Manifest.Filename,StringComparer.Ordinal)));
            Console.WriteLine("[Published] " + m.Filename);
        }
        finally { File.Delete(temp); }
    }

    static string CacheRoot => Path.GetFullPath(Environment.GetEnvironmentVariable("CODE_PACKAGE_CACHE") ??
        (OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CODE","Packages")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".cache","code","packages")));

    // An origin receipt allows an offline restore even in a fresh checkout without a lock.
    string ReceiptOrigin => remote == null ? Modules.Hash(Location) : Origin;
    internal IEnumerable<Entry> Cached(string id,string target)
    {
        var dir = Path.Combine(CacheRoot,Id(id));
        if (!Directory.Exists(dir)) yield break;
        foreach (var version in Directory.EnumerateDirectories(dir))
        {
            var parent = Path.Combine(version,target);
            if (!Directory.Exists(parent)) continue;
            foreach (var path in Directory.EnumerateDirectories(parent))
            {
                var receipt = Path.Combine(path,"origin.json");
                if (!File.Exists(receipt)) continue;
                var info = Project.Read<Locked>(receipt);
                if (info.Source == Name && info.Origin == ReceiptOrigin && info.Manifest.Id == id && info.Manifest.Target == target &&
                    Path.GetFileName(path) == info.Sha256) yield return new(info.Manifest,info.Sha256);
            }
        }
    }

    internal string Install(Locked item,bool restore,bool offline)
    {
        var m = item.Manifest;
        Check(m);
        if (!Regex.IsMatch(item.Sha256,@"\A[A-F0-9]{64}\z")) throw new InvalidDataException("Invalid package SHA-256");
        var parent = CacheRoot;
        foreach (var part in new[]{m.Id,m.Version,m.Target})
        {
            parent = Path.Combine(parent,part);
            if (new DirectoryInfo(parent).LinkTarget != null) throw new InvalidDataException("Unsafe cache path " + parent);
        }
        var folder = Path.Combine(parent,item.Sha256);
        var data = Path.Combine(folder,"files");
        if (new DirectoryInfo(folder).LinkTarget != null) throw new InvalidDataException("Unsafe package cache directory");
        if (!Directory.Exists(folder))
        {
            if (!restore || offline && remote != null)
                throw new InvalidDataException($"Missing cached package {m.Filename}. Run codec restore with repository access.");
            Directory.CreateDirectory(parent);
            var temp = Directory.CreateDirectory(Path.Combine(parent,Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                var file = Path.Combine(temp,m.Filename);
                Fetch(m.Filename,file,Limit);
                if (Modules.Digest(file) != item.Sha256) throw new InvalidDataException("Archive SHA-256 mismatch " + m.Filename);
                var manifest = Extract(file,Directory.CreateDirectory(Path.Combine(temp,"files")).FullName);
                if (Json(manifest) != Json(m)) throw new InvalidDataException("Package manifest differs from index or lock");
                Project.Save(Path.Combine(temp,"origin.json"),item with { Origin = ReceiptOrigin });
                try { Directory.Move(temp,folder); }
                catch (IOException) when (Directory.Exists(folder)) { }
            }
            finally { if (Directory.Exists(temp)) Directory.Delete(temp,true); }
        }
        var archive = new FileInfo(Path.Combine(folder,m.Filename));
        if (!archive.Exists || archive.LinkTarget != null || Modules.Digest(archive.FullName) != item.Sha256 ||
            Json(Project.Read<Manifest>(Path.Combine(data,"manifest.json"))) != Json(m))
            throw new InvalidDataException("Damaged package cache. Remove " + folder + " and run codec restore");
        // Bind the lock's expected payload hashes to the immutable archive even
        // if the extracted manifest and lock have both been edited.
        using var zip = ZipFile.OpenRead(archive.FullName);
        var entry = zip.GetEntry("manifest.json") ?? throw new InvalidDataException("Missing archive manifest");
        if (entry.Length > 4 << 20) throw new InvalidDataException("Package manifest too large");
        using var stream = entry.Open();
        if (Json(JsonSerializer.Deserialize<Manifest>(stream,Project.Json)) != Json(m))
            throw new InvalidDataException("Locked package manifest differs from archive " + m.Id);
        Verify(data,m);
        return Path.Combine(data,m.Library + ".codemeta");
    }
}
