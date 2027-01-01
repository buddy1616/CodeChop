using System.Text.Json;
using System.Text.Json.Nodes;

namespace CODE.Compiler;

internal static partial class Packages
{
    internal static string Discover(string action)
    {
        bool acceptsSource = action is "build" or "rebuild" or "run";
        string[] extensions = acceptsSource ? ["codesln", "codeproj", "code"] : ["codesln", "codeproj"];
        foreach (string extension in extensions)
        {
            var files = Directory.EnumerateFiles(Environment.CurrentDirectory,"*." + extension).Take(2).ToArray();
            if (files.Length == 1) return files[0];
            if (files.Length > 1) throw new ArgumentException($"Multiple .{extension} files found. Specify one with codec {action} <file.{extension}>.");
        }
        throw new ArgumentException(acceptsSource
            ? "No .codeproj, .codesln or .code file found in the current directory."
            : "No .codeproj or .codesln file found in the current directory.");
    }

    internal static PackageOptions Parse(string action,ref string[] args)
    {
        var paths = new List<string>();
        var options = new PackageOptions();
        for (int i=0;i<args.Length;i++)
            switch (args[i])
            {
                case "--target" when i+1 < args.Length: options = options with { Target = args[++i] }; break;
                case "--output" when action == "pack" && i+1 < args.Length: options = options with { Output = args[++i] }; break;
                case "--offline" when action == "restore": options = options with { Offline = true }; break;
                case "--locked" when action == "restore": options = options with { Locked = true }; break;
                case "--update" when action == "restore": options = options with { Update = true }; break;
                default: paths.Add(args[i]); break;
            }
        if (options.Locked && options.Update) throw new ArgumentException("Choose --locked or --update");
        args = paths.ToArray();
        return options;
    }

    internal static int Command(string[] args)
    {
        if (args is ["publish",var archive,"--repository",var folder])
        {
            new PackageRepository(Environment.CurrentDirectory,"publish",folder).Publish(archive);
            return 0;
        }
        if (args.Length == 0 || args[0] is not ("list" or "add" or "remove" or "search"))
            throw new ArgumentException("Expected package add, remove, list, search or publish");
        var action = args[0];
        string? file = null, version = null, source = null;
        var value = action == "list" ? "" : args.Length > 1 ? args[1] : throw new ArgumentException("Missing package ID or search text");
        for (int i=action == "list" ? 1 : 2;i<args.Length;i+=2)
        {
            if (i+1 == args.Length) throw new ArgumentException("Missing value for " + args[i]);
            switch (args[i])
            {
                case "--project": file = args[i+1]; break;
                case "--version" when action == "add": version = args[i+1]; break;
                case "--source" when action is "add" or "search": source = args[i+1]; break;
                default: throw new ArgumentException("Unexpected option " + args[i]);
            }
        }
        file = Path.GetFullPath(file ?? Discover("package " + action));
        var dir = Path.GetDirectoryName(file)!;
        var files = file.EndsWith(".codesln") ? Project.Read<Solution>(file).Projects.Select(x => Path.GetFullPath(x,dir)).Distinct(ProjectGraph.Paths).ToArray() : [file];
        if (action is "add" or "remove" && files.Length != 1) throw new ArgumentException("Select one project with --project file.codeproj");
        foreach (var path in files)
        {
            if (!path.EndsWith(".codeproj")) throw new ArgumentException("Expected a .codeproj");
            var p = Project.Read<Project>(path);
            var refs = (p.PackageReferences ?? []).ToList();
            var sources = PackageRepository.Sources(p,Path.GetDirectoryName(path)!);
            if (source != null && !sources.ContainsKey(source)) throw new ArgumentException("Unknown package source " + source);
            if (action == "list")
            {
                Console.WriteLine(path);
                foreach (var r in refs) Console.WriteLine($"{r.Id} {r.Version} {r.Source}");
                continue;
            }
            if (action == "search")
            {
                foreach (var repo in sources.Values.Where(r => source == null || r.Name == source))
                    foreach (var m in repo.Index(false).Select(e => e.Manifest).Where(m => m.Id.Contains(value,StringComparison.OrdinalIgnoreCase)))
                        Console.WriteLine($"{m.Id} {m.Version} {m.Target} {repo.Name} {m.Description}");
                continue;
            }
            var id = Id(value);
            var removed = refs.RemoveAll(r => Id(r.Id) == id);
            if (action == "add")
            {
                if (version == null) throw new ArgumentException("Specify --version");
                Range(version);
                refs.Add(new(id,version,source));
            }
            else if (removed == 0) throw new ArgumentException("No package reference " + id);
            var root = JsonNode.Parse(File.ReadAllText(path),new JsonNodeOptions { PropertyNameCaseInsensitive = true })!.AsObject();
            root["packageReferences"] = JsonSerializer.SerializeToNode(refs,Project.Json);
            Atomic(path,Json(root));
            Console.WriteLine($"Updated {path}. Run codec restore.");
        }
        return 0;
    }
}
