namespace CODE.Compiler;

public record LibraryReference(string? Target = null, string[]? SearchPaths = null, string[]? Libraries = null,
    string[]? LinkInputs = null, string[]? Sources = null, string[]? Deploy = null);

sealed class LinkPlan
{
    readonly List<string> referenceRoots = [];
    internal bool ApplicationFile(string path) => !referenceRoots.Any(root =>
        path == root || path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    internal readonly List<string> ArchiveObjects = [], Whole = [], NativeFiles = [], Paths = [], Inputs = [], Sources = [], Copies = [], Libraries = [];

    internal LinkPlan(string directory, NativeTarget target, LibraryReference[]? references)
    {
        bool windows = target.Windows;
        string Full(string file) => Path.GetFullPath(file, directory);
        foreach (var group in references ?? [])
        {
            if (group.Target != null) NativeTarget.Select(group.Target);
            referenceRoots.AddRange((group.Sources ?? []).Select(Full));
            if (group.Target != null && target.Name != group.Target) continue;
            foreach (var folder in group.SearchPaths ?? [])
            {
                var path = Full(folder);
                if (!Directory.Exists(path)) throw new DirectoryNotFoundException("Missing library search path " + path);
                Paths.Add(path);
            }
            foreach (var source in group.Sources ?? [])
            {
                var path = Full(source);
                if (Directory.Exists(path)) Sources.AddRange(Directory.EnumerateFiles(path, "*.code", SearchOption.AllDirectories).Order());
                else if (File.Exists(path)) Sources.Add(path);
                else throw new FileNotFoundException("Missing CODE library " + path);
            }
            Inputs.AddRange((group.LinkInputs ?? []).Select(Full));
            Libraries.AddRange(group.Libraries ?? []);
            Copies.AddRange(group.Deploy ?? []);
        }
        if (!target.Hosted && (Copies.Count != 0 || Libraries.Count != 0))
            throw new InvalidDataException("Hosted libraries and deployment are unavailable on " + target.Name);
        string Resolve(string file)
        {
            var path = new[] { Full(file) }.Concat(Paths.Select(p => Path.Combine(p, file))).FirstOrDefault(File.Exists);
            if (path == null) throw new FileNotFoundException("Missing native dependency " + file);
            if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".so", StringComparison.Ordinal) || Path.GetFileName(path).Contains(".so."))
            {
                using var stream = File.OpenRead(path);
                if (stream.Length < 64) throw new InvalidDataException("Invalid native library header " + path);
                using var reader = new BinaryReader(stream);
                bool compatible;
                if (windows)
                {
                    compatible = reader.ReadUInt16() == 0x5a4d;
                    if (compatible)
                    {
                        stream.Position = 60;
                        stream.Position = reader.ReadUInt32();
                        compatible = stream.Position + 6 <= stream.Length && reader.ReadUInt32() == 0x4550 && reader.ReadUInt16() == 0x8664;
                    }
                }
                else
                {
                    compatible = reader.ReadUInt32() == 0x464c457f && reader.ReadByte() == 2 && reader.ReadByte() == 1;
                    stream.Position = 18;
                    compatible = compatible && reader.ReadUInt16() == (target.Arm ? 183 : 62);
                }
                if (!compatible) throw new InvalidDataException("Incompatible native library for " + (windows ? "Windows" : "Linux") + (target.Arm ? " ARM64: " : " x64: ") + path);
            }
            return path;
        }
        for (int i = 0; i < Copies.Count; i++) Copies[i] = Resolve(Copies[i]);
        for (int i = 0; i < Libraries.Count; i++)
        {
            var library = Resolve(Libraries[i]);
            NativeFiles.Add(library);
            Paths.Add(Path.GetDirectoryName(library)!);
            Libraries[i] = Path.GetFileName(library);
        }
        ArchiveObjects.AddRange(Inputs);
        foreach (var input in Inputs) if (!File.Exists(input)) throw new FileNotFoundException("Missing linker input " + input);
    }

    internal void Deploy(string output)
    {
        foreach (var file in Copies)
        {
            var destination = Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileName(file));
            if (destination == output) throw new InvalidDataException("Library conflicts with executable " + output);
            if (!ProjectGraph.Paths.Equals(file,destination)) File.Copy(file, destination, true);
        }
    }
}
