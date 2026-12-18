using CODE.Compiler;
using CODE.LanguageService;

var root = Directory.CreateTempSubdirectory("code tests ").FullName;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}
async Task Native(string file, string expected)
{
    var exe = await Project.Build(file);
    var result = await Processes.Run(root, exe);
    Check(result.Exit == 0 && result.Output.TrimEnd() == expected, file + " native output: " + expected);
}
try
{
    foreach (var free in new[] { false, true })
    {
        var path = Path.Combine(root, free ? "Free" : "Standard", "Demo.codeproj");
        var solution = Project.Create(path, free);
        await Native(solution, "Hello, World!");
        if (!free)
        {
            Workspace.ConvertMode(path);
            await Native(path, "Hello, World!");
            Workspace.ConvertMode(path);
            await Native(path, "Hello, World!");
        }
        await Project.Build(path, "clean");
        Project.Save(path, Project.Read<Project>(path) with { Target = "win-x64" });
        var pe = await Project.Build(path);
        using var reader = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(pe));
        Check(reader.PEHeaders.CoffHeader.Machine == System.Reflection.PortableExecutable.Machine.Amd64 &&
              !reader.HasMetadata, "Windows native x64");
    }
    var project = Path.Combine(root, "Multi", "Demo.codeproj");
    Project.Create(project, true);
    var dir = Path.GetDirectoryName(project)!;
    File.WriteAllText(Path.Combine(dir, "Program.code"), "var a = new A(); a.Greet(\"quote: \\\" hello\");");
    Directory.CreateDirectory(Path.Combine(dir, "nested"));
    var other = Path.Combine(dir, "nested", "Z.code");
    File.WriteAllText(other, "class A { void Greet(string s) { say(s); } } void say(string x) { Console.WriteLine(x); }");
    await Native(project, "quote: \" hello");
    File.AppendAllText(other, "\nMissing();");
    try { await Project.Build(project); throw new Exception("Invalid project built"); }
    catch (InvalidDataException e) { Check(e.Message.Contains(other + "(2,1)"), "multiple top-level files diagnosed"); }
    foreach (var bad in new[] { "Missing();", "Console.WriteLine(;", "@", "class X {} class X {}" })
        Check(new Compilation([("bad.code", bad)], "Freeball", "bad").Errors.Count > 0, "reject " + bad);

    var sln = Path.Combine(root, "Hello.sln");
    var csproj = Path.Combine(root, "Hello.csproj");
    var cs = Path.Combine(root, "Hello.cs");
    File.WriteAllText(csproj, """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>""");
    File.WriteAllText(cs, "System.Console.WriteLine(\"before\");");
    foreach (var args2 in new[] { new[] { "new", "sln", "-n", "Hello", "-f", "sln" }, new[] { "sln", sln, "add", csproj } })
    {
        var r = await Processes.Run(root, "dotnet", args2);
        if (r.Exit != 0) throw new Exception(r.Output);
    }
    Check(Workspace.Projects(sln).Single() == csproj && Workspace.Files(csproj).Contains(cs), "VS explorer");
    foreach (var f in new[] { sln, csproj, cs })
    {
        var doc = new Document(f);
        var updated = f == cs ? doc.Text.Replace("before", "after") : doc.Text + Environment.NewLine;
        doc.Save(updated);
        Check(new Document(f).Text == updated, "round-trip " + Path.GetExtension(f));
    }
    var build = await Workspace.Managed(sln, "build");
    if (build.Exit != 0) throw new Exception(build.Output);
    var run = await Workspace.Managed(csproj, "run");
    Check(run.Exit == 0 && run.Output.Trim() == "after", "Roslyn build and run");
    File.WriteAllText(cs, "int x = ;");
    var error = await Workspace.Managed(csproj, "build");
    Check(error.Exit != 0 && error.Output.Contains("CS1525"), "Roslyn diagnostics");
}
finally { Directory.Delete(root, true); }
