using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CODE.Compiler;

namespace CODE.LanguageService;

public sealed class Document(string path)
{
    public string Path { get; private set; } = path;
    byte[] original = File.ReadAllBytes(path);
    public string Text
    {
        get
        {
            using var reader = new StreamReader(new MemoryStream(original), new UTF8Encoding(false, true));
            return reader.ReadToEnd();
        }
    }

    public void Save(string text)
    {
        if (!original.SequenceEqual(File.ReadAllBytes(Path)))
            throw new IOException($"Changed outside the editor: {Path}. Reopen before saving.");
        using var reader = new StreamReader(new MemoryStream(original), new UTF8Encoding(false, true));
        reader.Peek();
        File.WriteAllText(Path, text, reader.CurrentEncoding);
        original = File.ReadAllBytes(Path);
    }
    public void Rename(string target)
    {
        File.Move(Path, target);
        Path = target;
    }
}

public static class Workspace
{
    public static string[] Projects(string file)
    {
        var dir = Path.GetDirectoryName(file)!;
        IEnumerable<string> items = Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".codesln" => Project.Read<Solution>(file).Projects,
            ".slnx" => XDocument.Load(file).Descendants("Project").Select(x => x.Attribute("Path")!.Value),
            ".sln" => Regex.Matches(File.ReadAllText(file),
                """(?im)^\s*Project\("[^"]+"\)\s*=\s*"[^"]*",\s*"([^"]+proj)" """.Trim())
                .Select(m => m.Groups[1].Value),
            _ => [file]
        };
        return items.Select(p => Path.GetFullPath(p.Replace('\\', '/'), dir)).ToArray();
    }

    public static IEnumerable<string> Files(string project)
    {
        var dir = Path.GetDirectoryName(project)!;
        if (project.EndsWith(".codeproj")) return Project.Read<Project>(project).Sources(dir);
        var files = Directory.EnumerateFiles(dir, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden
        }).Where(f => !Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar)
            .Any(part => part is "bin" or "obj" or ".git" or ".vs") &&
            Path.GetExtension(f) is ".cs" or ".xaml" or ".axaml" or ".json" or ".config" or ".props" or ".targets" or ".fs" or ".vb" or ".cpp" or ".h");
        var linked = XDocument.Load(project).Descendants().Where(x => x.Name.LocalName == "Compile")
            .Select(x => (string?)x.Attribute("Include")).OfType<string>()
            .Where(p => !p.Contains('*') && !p.Contains('$'))
            .Select(p => Path.GetFullPath(p.Replace('\\', '/'), dir)).Where(File.Exists);
        return files.Concat(linked).Distinct().Order();
    }

    public static Task<(int Exit, string Output)> Managed(string file, string action, CancellationToken cancellation = default) =>
        Processes.Run(cancellation, Path.GetDirectoryName(file)!, "dotnet", action switch
        {
            "rebuild" => ["build", file, "-t:Rebuild"],
            "run" => ["run", "--no-build", "--project", file],
            "clean" => ["clean", file],
            "build" => ["build", file],
            _ => throw new ArgumentException(action)
        });

    public static void ConvertMode(string file)
    {
        var project = Project.Read<Project>(file);
        var dir = Path.GetDirectoryName(file)!;
        var bootstrap = Path.Combine(dir, "Bootstrap.code");
        bool standard = project.EntryPoint == "Standard";
        if (standard)
        {
            if (File.Exists(bootstrap)) throw new IOException("Bootstrap.code already exists");
            File.WriteAllText(bootstrap, Project.Bootstrap + "\n");
        }
        else
        {
            if (!File.Exists(bootstrap) || File.ReadAllText(bootstrap).Trim() != Project.Bootstrap)
                throw new IOException("Custom top-level logic preserved. Restore Program.Main and the generated Bootstrap.code before converting.");
            File.Delete(bootstrap);
        }
        try { Project.Save(file, project with { EntryPoint = standard ? "Freeball" : "Standard" }); }
        catch
        {
            if (standard) File.Delete(bootstrap);
            else File.WriteAllText(bootstrap, Project.Bootstrap + "\n");
            throw;
        }
    }
}
