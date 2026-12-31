using Node = CODE.Compiler.ProjectGraph.Node;
using static CODE.Compiler.Packages;

namespace CODE.Compiler;

// Resolve one target across the solution, then project each root's reachable
// packages into its own lock. Build never enters the repository query path.
internal sealed class PackageResolver(string target,PackageOptions options,bool restore)
{
    record Request(Node Owner,string Id,string Version,string? Source,Requirement? Required = null);
    readonly Dictionary<Node,Dictionary<string,PackageRepository>> repositories = [];
    readonly Dictionary<Node,PackageLock> locks = [];
    readonly Dictionary<string,(Locked Item,string Location)> pins = [];
    readonly Dictionary<string,Locked> selected = [];
    readonly Dictionary<string,PackageRepository> origins = [];
    readonly Dictionary<string,string> explicitSources = [];
    bool Strict => !restore || options.Locked;
    string failure = "";
    int attempts;
    static string LockPath(Node n) => Path.ChangeExtension(n.File,".codelock");

    internal void Resolve(Node[] nodes)
    {
        var requests = new List<Request>();
        foreach (var n in nodes)
        {
            var refs = n.Config.PackageReferences ?? [];
            var path = LockPath(n);
            if (refs.Length == 0 && !File.Exists(path)) continue;
            if (refs.Select(r => Id(r.Id)).Distinct().Count() != refs.Length)
                throw new InvalidDataException("Duplicate package identity in " + n.File);
            repositories[n] = PackageRepository.Sources(n.Config,n.Dir);
            var state = locks[n] = File.Exists(path) ? Project.Read<PackageLock>(path) : new(new(StringComparer.Ordinal));
            var existing = state.Targets.GetValueOrDefault(target);
            if (Strict && refs.Length > 0 && existing == null)
                throw new InvalidDataException($"Missing lock for {n.File} ({target}). Run codec restore.");
            foreach (var entry in existing ?? [])
            {
                var id = entry.Manifest.Id;
                if (!repositories[n].TryGetValue(entry.Source,out var repo) || repo.Origin != entry.Origin)
                {
                    if (Strict) throw new InvalidDataException("Stale package origin for " + id + ". Run codec restore.");
                    continue;
                }
                if (!pins.TryAdd(id,(entry,repo.Location)) && Strict)
                {
                    var prior = pins[id];
                    if (prior.Location != repo.Location || Json(prior.Item with { Origin = entry.Origin }) != Json(entry))
                        throw new InvalidDataException("Conflicting package locks for " + id + ". Run codec restore --update");
                }
            }
            foreach (var r in refs)
            {
                var id = Id(r.Id);
                Range(r.Version);
                if (r.Source != null && !explicitSources.TryAdd(id,r.Source) && explicitSources[id] != r.Source)
                    throw new InvalidDataException("Conflicting package sources for " + id);
                requests.Add(new(n,id,r.Version,r.Source));
            }
        }
        if (requests.Count == 0 && locks.Count == 0) return;
        if (!Solve(requests)) throw new InvalidDataException($"Package conflict or unavailable package ({target}): {failure}. Run codec restore{(options.Offline ? " with repository access" : "")}.");
        var paths = new Dictionary<string,string>();
        foreach (var (id,item) in selected)
            paths[id] = origins[id].Install(item,restore,options.Offline);

        var pending = new Dictionary<string,string>();
        foreach (var (node,state) in locks)
        {
            var reached = new HashSet<string>();
            void Visit(string id)
            {
                if (!reached.Add(id)) return;
                foreach (var dep in selected[id].Manifest.Dependencies) Visit(dep.Id);
            }
            foreach (var request in requests.Where(r => r.Owner == node)) Visit(request.Id);
            Locked Local(string id)
            {
                var item = selected[id];
                if (!repositories[node].TryGetValue(item.Source,out var repo) || repo.Location != origins[id].Location)
                    throw new InvalidDataException($"Unconfigured source {item.Source} for {id} in {node.File}");
                return item with { Origin = repo.Origin };
            }
            var items = node.Packages = reached.Order(StringComparer.Ordinal).Select(Local).ToArray();
            if (Strict && Json(state.Targets.GetValueOrDefault(target) ?? []) != Json(items))
                throw new InvalidDataException("Stale package lock for " + node.File + ". Run codec restore.");
            if (items.Length > 0)
            {
                var refs = items.Select(p => new Dependency(paths[p.Manifest.Id])).ToArray();
                var t = NativeTarget.Select(target);
                _ = new Modules(new Project("PackageValidation",CompiledReferences:refs),t,node.Dir,new LinkPlan(node.Dir,t,null));
                node.Config = node.Config with { CompiledReferences = [..node.Config.CompiledReferences ?? [],..refs] };
            }
            if (!Strict)
            {
                state.Targets[target] = items;
                pending[LockPath(node)] = Json(state);
            }
        }
        foreach (var (path,json) in pending)
            if (!File.Exists(path) || File.ReadAllText(path) != json) Atomic(path,json);
        if (restore)
            foreach (var item in selected.Values)
                Console.WriteLine($"[Restored] {item.Manifest.Id} {item.Manifest.Version} ({target}) {item.Source}");
    }

    IEnumerable<(Locked Item,PackageRepository Repo)> Candidates(Request request)
    {
        var id = request.Id;
        var source = explicitSources.GetValueOrDefault(id) ?? request.Source;
        var repos = repositories[request.Owner].Values.Where(r => source == null || source == r.Name).ToArray();
        if (!options.Update && pins.TryGetValue(id,out var pin))
        {
            var repo = repos.SingleOrDefault(r => r.Name == pin.Item.Source && r.Location == pin.Location);
            if (repo != null) yield return (pin.Item with { Origin = repo.Origin },repo);
        }
        if (Strict) yield break;
        var results = repos.SelectMany(r => r.Index(options.Offline)
            .Concat(options.Offline ? r.Cached(id,target) : []).DistinctBy(e => (e.Manifest.Filename,e.Sha256))
            .Where(e => e.Manifest.Id == id && e.Manifest.Target == target)
            .Select(e => (Item:new Locked(e.Manifest,e.Sha256,r.Name,r.Origin),Repo:r))).ToList();
        if (results.GroupBy(x => x.Item.Manifest.Version).Any(g => g.Select(x => x.Item.Sha256).Distinct().Count() > 1))
            throw new InvalidDataException("Conflicting package contents for " + id);
        if (results.Select(x => x.Repo.Name).Distinct().Count() > 1)
            throw new InvalidDataException("Ambiguous package source for " + id);
        foreach (var candidate in results.OrderByDescending(x => Number(x.Item.Manifest.Version)))
            yield return candidate;
    }

    bool Accept(Request r,Locked item,PackageRepository repo)
    {
        var m = item.Manifest;
        var source = explicitSources.GetValueOrDefault(r.Id) ?? r.Source;
        return m.Id == r.Id && m.Target == target && m.Abi == 2 && Range(r.Version)(Number(m.Version)) &&
            (source == null || source == repo.Name) &&
            repositories[r.Owner].TryGetValue(repo.Name,out var local) && local.Location == repo.Location &&
            (r.Required == null || r.Required.Library == m.Library && r.Required.Fingerprint == m.Fingerprint);
    }

    bool Solve(List<Request> requests)
    {
        if (++attempts > 10000 || selected.Count > 256) throw new InvalidDataException("Package graph resolution limit exceeded");
        foreach (var r in requests)
            if (selected.TryGetValue(r.Id,out var item) && !Accept(r,item,origins[r.Id]))
            {
                failure = $"{r.Owner.File} requires {r.Id} {r.Version} with compatible origin and interface, found {item.Manifest.Version}";
                return false;
            }
        var next = requests.FirstOrDefault(r => !selected.ContainsKey(r.Id));
        if (next == null) return true;
        failure = $"{next.Owner.File} requires {next.Id} {next.Version} from {next.Source ?? "configured repositories"} (ABI 2)";
        foreach (var (candidate,repo) in Candidates(next))
        {
            var m = candidate.Manifest;
            if (!Accept(next,candidate,repo)) continue;
            Check(m);
            if (selected.Values.Any(x => string.Equals(x.Manifest.Library,m.Library,StringComparison.OrdinalIgnoreCase)))
            {
                failure = "Duplicate library identity " + m.Library;
                continue;
            }
            selected[next.Id] = candidate;
            origins[next.Id] = repo;
            var more = m.Dependencies.Select(d => new Request(next.Owner,d.Id,d.Version,repo.Name,d));
            if (Solve([..requests,..more])) return true;
            selected.Remove(next.Id);
            origins.Remove(next.Id);
        }
        return false;
    }
}
