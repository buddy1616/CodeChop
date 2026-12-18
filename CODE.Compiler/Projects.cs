using System.Text.Json;
using System.Text.Json.Serialization;

namespace CODE.Compiler;

public record Solution(string[] Projects, string StartupProject);
public record Project(string OutputName, string EntryPoint = "Standard", string? Target = null,
    string[]? Exclude = null, string[]? AdditionalSources = null, bool Optimize = false,
    string OutputType = "Exe")
{
    public const string Hello = "Console.WriteLine(\"Hello, World!\");";
    public const string Bootstrap = "new Program().Main();";
    public const string Template = "class Program {\n    void Main() {\n        " + Hello + "\n    }\n}\n";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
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

    public static async Task<string> Build(string file, string action = "build")
    {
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
                var result = await Build(Path.GetFullPath(item, dir), action);
                if (item == solution.StartupProject) startup = result;
            }
            return startup;
        }
        if (!file.EndsWith(".codeproj")) throw new InvalidDataException("Expected a CODE project or solution");
        var p = Read<Project>(file);
        if (p.OutputType != "Exe" || string.IsNullOrWhiteSpace(p.OutputName) ||
            p.OutputName is "." or ".." || p.OutputName != Path.GetFileName(p.OutputName))
            throw new InvalidDataException("Expected Exe and a simple output name");
        bool win = p.Target switch
        {
            null => OperatingSystem.IsWindows(),
            "win-x64" => true,
            "linux-x64" => false,
            _ => throw new InvalidDataException("Unknown target")
        };
        var output = Path.Combine(dir, "bin", win ? "win-x64" : "linux-x64", p.OutputName + (win ? ".exe" : ""));
        if (action is "clean" or "rebuild" && File.Exists(output)) File.Delete(output);
        if (action == "clean") return output;
        var c = new Compilation(p.Sources(dir).Select(f => (f, File.ReadAllText(f))), p.EntryPoint, file);
        if (c.Errors.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, c.Errors));
        await Native.Build(c, output, win, p.Optimize);
        return output;
    }
}
