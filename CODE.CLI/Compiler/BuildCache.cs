using System.Text.Json;

namespace CODE.Compiler;

// A receipt is published only after successful linking, deployment and staging.
// Paths used for deletion are reconstructed from the project, never taken
// verbatim from a potentially edited cache file.
sealed class BuildCache(string project, string output, NativeTarget target, Project config, BuildOptions options, string action)
{
    record Receipt(string Owner, string Fingerprint, Dictionary<string,string> Products, string[] Copies);
    string ReceiptPath => output + ".codebuild.json";
    string DirectoryName => Path.GetDirectoryName(output)!;
    string Label => $"{config.OutputName} ({target.Name})";
    string? fingerprint;
    string[] copies = [];
    Receipt? previous;
    readonly HashSet<string> products = new(ProjectGraph.Paths);

    Receipt? Read()
    {
        if (!File.Exists(ReceiptPath)) return null;
        try
        {
            var saved = Project.Read<Receipt>(ReceiptPath);
            return saved.Owner == project && saved.Products != null && saved.Copies != null ? saved : null;
        }
        catch (JsonException) { return null; }
        catch (InvalidDataException) { return null; }
    }

    IEnumerable<string> Primary()
    {
        yield return output;
        if (config.OutputType is "StaticLibrary" or "DynamicLibrary")
        {
            yield return Path.ChangeExtension(output,".codemeta");
            if (config.GenerateHeader) yield return Path.ChangeExtension(output,".h");
            if (target.Windows && config.OutputType == "DynamicLibrary") yield return Path.ChangeExtension(output,".lib");
        }
    }

    internal void Clean()
    {
        var saved = Read();
        if (saved == null) return;
        var root = Path.GetDirectoryName(project)!;
        for (var d = new DirectoryInfo(DirectoryName); d != null && !ProjectGraph.Paths.Equals(d.FullName,root); d = d.Parent)
            if (d.LinkTarget != null) throw new IOException("Refusing to clean through a symbolic link: " + d.FullName);
        var allowed = Primary().Append(output+".ll").Append(output+".pdb").ToHashSet(ProjectGraph.Paths);
        foreach (var name in saved.Copies)
            if (!string.IsNullOrWhiteSpace(name) && name == Path.GetFileName(name) &&
                (name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase) || name.EndsWith(".so") || name.Contains(".so.")))
                allowed.Add(Path.Combine(DirectoryName,name));
        foreach (var file in allowed)
            if (Path.GetExtension(file).ToLowerInvariant() is not (".code" or ".codeproj" or ".codesln") &&
                saved.Products.TryGetValue(file,out var digest) && File.Exists(file) &&
                new FileInfo(file).LinkTarget == null && Modules.Digest(file) == digest)
                File.Delete(file);
        File.Delete(ReceiptPath);
        options.Status?.Invoke($"[Cleaned] {Label}");
    }

    IEnumerable<string> Tools(LinkPlan plan)
    {
        yield return Native.FindLlvmTool("llc","clang");
        if (target.Microsoft) yield return Native.FindLlvmTool("lld-link");
        else if (config.OutputType == "StaticLibrary")
        {
            yield return Native.FindLlvmTool("llvm-ar");
            if (plan.ArchiveObjects.Count > 0) yield return Native.FindLlvmTool("ld.lld");
        }
        else if (!target.Hosted)
        {
            if (config.OutputType == "Kernel" || plan.Inputs.Count > 0)
                yield return Native.FindLlvmTool("ld.lld");
        }
        else
        {
            foreach (var tool in new[]{target.Compiler,"ld","as"})
            {
                var file = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator)
                    .Where(Path.IsPathFullyQualified).Select(dir => Path.Combine(dir,tool)).FirstOrDefault(File.Exists);
                if (file != null) yield return file;
            }
        }
    }

    internal bool Current(IEnumerable<string> sources, LinkPlan plan, Modules modules)
    {
        products.UnionWith(Primary());
        if (options.Debug && target.Windows && !modules.Static) products.Add(output+".pdb");
        if (options.EmitIr) products.Add(output+".ll");
        if (options.BootDirectory != null) products.Add(Path.Combine(options.BootDirectory,"EFI","BOOT","BOOTX64.EFI"));
        copies = plan.Copies.Where(f => !ProjectGraph.Paths.Equals(Path.GetDirectoryName(f), DirectoryName))
            .Select(f => Path.GetFileName(f)).ToArray();
        foreach (var name in copies)
            if (!products.Add(Path.Combine(DirectoryName,name))) throw new InvalidDataException("Library conflicts with output " + name);

        var files = sources.Append(project).Concat(modules.Imports.Keys).Concat(modules.Artifacts)
            .Concat(plan.Inputs).Concat(plan.Whole).Concat(plan.NativeFiles).Concat(plan.Copies)
            .Distinct(ProjectGraph.Paths).ToArray();
        foreach (var path in products.Append(ReceiptPath))
            if (files.Contains(path,ProjectGraph.Paths) || new FileInfo(path).LinkTarget != null)
                throw new IOException("Output conflicts with input or symbolic link " + path);
        var inputs = files.Select(path => (Path:path, Digest:Modules.Digest(path))).ToArray();
        var tools = Tools(plan).Select(path => new { path, hash = Modules.Digest(path) }).ToArray();
        fingerprint = Modules.Hash(JsonSerializer.Serialize(new
        {
            compiler = typeof(Project).Assembly.ManifestModule.ModuleVersionId,
            version = typeof(Project).Assembly.GetName().Version, abi = 3, target, output, options,
            config, options.PackageFingerprint, tools, inputs = inputs.Select(i => new {i.Path,i.Digest}),
            environment = new[]{"PATH","LIB","LIBRARY_PATH","COMPILER_PATH","GCC_EXEC_PREFIX","LD_LIBRARY_PATH"}
                .Select(Environment.GetEnvironmentVariable)
        }));
        previous = Read();
        if (action == "rebuild" || previous?.Fingerprint != fingerprint ||
            !products.All(path => File.Exists(path) && previous.Products.GetValueOrDefault(path) == Modules.Digest(path)) ||
            target.Hosted && !target.Windows && config.OutputType == "Exe" &&
            !OperatingSystem.IsWindows() && (File.GetUnixFileMode(output) & UnixFileMode.UserExecute) == 0)
            return false;
        options.Status?.Invoke($"[Up to date] {Label}");
        return true;
    }

    internal void Complete()
    {
        var hashes = products.ToDictionary(f => f,Modules.Digest,ProjectGraph.Paths);
        // Preserve receipt ownership of optional outputs across a normal build.
        if (previous != null)
            foreach (var sidecar in new[] { output+".ll", output+".pdb" })
                if (previous.Products.TryGetValue(sidecar, out var priorHash))
                    hashes.TryAdd(sidecar, priorHash);
        var receipt = new Receipt(project,fingerprint!,hashes,copies);
        string temp = ReceiptPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            Project.Save(temp,receipt);
            File.Move(temp,ReceiptPath,true);
        }
        finally { File.Delete(temp); }
        options.Status?.Invoke($"[Built] {Label}");
    }
}
