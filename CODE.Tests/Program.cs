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
    var loose = Directory.CreateDirectory(Path.Combine(root, "Loose files")).FullName;
    var cli = Path.Combine(AppContext.BaseDirectory, "codec.dll");
    Task<(int Exit, string Output)> Codec(params string[] arguments) =>
        Processes.Run(loose, "dotnet", [cli, .. arguments]);
    var hello = Path.Combine(loose, "Hello.code");
    var helper = Path.Combine(loose, "Utilities.code");
    File.WriteAllText(hello, Project.Hello);
    File.WriteAllText(helper, "invalid");
    var direct = await Codec("Hello.code");
    var binary = Path.Combine(loose, OperatingSystem.IsWindows() ? "Hello.exe" : "Hello");
    Check(direct.Exit == 0 && direct.Output.Trim() == binary &&
          (await Processes.Run(loose, binary)).Output.Trim() == "Hello, World!", "single file ignores siblings");
    File.WriteAllText(hello, Project.Template);
    var standard = await Codec("run", "Hello.code");
    Check(standard.Exit == 0 && standard.Output.Trim() == "Hello, World!", "infer Standard and rebuild");
    File.WriteAllText(hello, "print();");
    File.WriteAllText(helper, "void print() { Console.WriteLine(\"multi\"); }");
    var custom = OperatingSystem.IsWindows() ? "My App.exe" : "My App";
    var multi = await Codec("run", "Hello.code", "Utilities.code", "-o", custom);
    Check(multi.Exit == 0 && multi.Output.Trim() == "multi" && File.Exists(Path.Combine(loose, custom)),
        "multiple sources and custom output");
    var glob = await Codec("build", "*.code", "Hello.code");
    Check(glob.Exit == 0 && (await Processes.Run(loose, binary)).Output.Trim() == "multi",
        "expand wildcard and deduplicate sources");
    Check((await Codec("Missing*.code")).Exit != 0, "reject empty wildcard");
    Check((await Codec("*.code", "-o")).Exit != 0, "reject missing output argument");
    Check((await Codec("*.code", "-o", "Hello.code")).Exit != 0 && File.ReadAllText(hello) == "print();",
        "preserve input files");
    File.WriteAllText(helper, Project.Hello);
    var conflict = await Codec("run", "*.code");
    Check(conflict.Exit != 0 && conflict.Output.Contains("Only one Freeball"), "reject multiple entry files");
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
