#:property PublishAot=false
#:project ../CODE.CLI/CODE.CLI.csproj
using CODE.Compiler;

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
    Check(result.Exit == 0 && result.Output.TrimEnd().ReplaceLineEndings("\n") == expected, file + " native output: " + expected);
}
try
{
    var loose = Directory.CreateDirectory(Path.Combine(root, "Loose files")).FullName;
    var cli = Path.Combine(AppContext.BaseDirectory, "codec.dll");
    Task<(int Exit, string Output)> Codec(params string[] arguments) =>
        Processes.Run(loose, "dotnet", [cli, .. arguments]);
    var nestedDirectory = Directory.CreateDirectory(Path.Combine(loose, "Nested")).FullName;
    Project.Save(Path.Combine(nestedDirectory, "Ignored.codeproj"), new Project("Ignored"));
    Project.Save(Path.Combine(nestedDirectory, "Ignored.codesln"), new Solution(["Ignored.codeproj"], "Ignored.codeproj"));
    var missingProject = await Codec("build");
    Check(missingProject.Exit != 0 && missingProject.Output.Contains("No .codeproj"), "build ignores nested projects");
    var missingRun = await Codec("run");
    Check(missingRun.Exit != 0 && missingRun.Output.Contains("No .codeproj"), "run ignores nested projects");
    var hello = Path.Combine(loose, "Hello.code");
    var helper = Path.Combine(loose, "Utilities.code");
    File.WriteAllText(hello, Project.Hello);
    var sourceBuild = await Codec("build");
    var sourceExe = sourceBuild.Output.Trim().Split('\n')[^1];
    Check(sourceBuild.Exit == 0 && File.Exists(sourceExe) &&
          (await Processes.Run(loose, sourceExe)).Output.Trim() == "Hello, World!", "build discovers a single source");
    File.WriteAllText(hello, "Terminal.sendLine(Environment.getArguments()[0]); Environment.exit(7);");
    var sourceRun = await Codec("run", "--", "two words");
    Check(sourceRun.Exit == 7 && sourceRun.Output.Trim() == "two words", "run discovers source and forwards arguments and exit code");
    File.WriteAllText(hello, Project.Hello);
    Check((await Codec("rebuild")).Exit == 0 && (await Codec("run")).Output.Trim() == "Hello, World!",
          "rebuild and run discover a single source without arguments");
    Check((await Codec("clean")).Output.Contains("No .codeproj"), "clean still requires a project or solution");
    File.WriteAllText(helper, "");
    foreach (var command in new[] { "build", "run", "rebuild" })
    {
        var ambiguous = await Codec(command);
        Check(ambiguous.Exit != 0 && ambiguous.Output.Contains($"codec {command} <file.code>"),
              command + " rejects ambiguous sources");
    }
    File.Delete(helper);
    Project.Save(Path.Combine(loose, "My Project.codeproj"), new Project("Discovered", "Freeball"));
    var discovered = await Codec("build");
    Check(discovered.Exit == 0 && File.Exists(discovered.Output.Trim().Split('\n')[^1]) &&
          (await Processes.Run(loose, discovered.Output.Trim().Split('\n')[^1])).Output.Trim() == "Hello, World!",
          "build discovers and compiles the only local project");
    File.WriteAllText(hello, "Terminal.sendLine(42); Environment.exit(7);");
    var localRun = await Codec("run");
    Check(localRun.Exit == 7 && localRun.Output.Trim() == "42", "run rebuilds the local project and forwards its exit code");
    File.WriteAllText(hello, "Terminal.sendLine(Environment.getArguments()[0]);");
    var localArgs = await Codec("run", "--", "two words");
    Check(localArgs.Exit == 0 && localArgs.Output.Trim() == "two words", "run forwards arguments to the discovered project");
    File.WriteAllText(hello, Project.Hello);
    var startup = Directory.CreateDirectory(Path.Combine(root, "Startup")).FullName;
    var startupFile = Path.Combine(startup, "App.codeproj");
    Project.Save(startupFile, new Project("Startup", "Freeball"));
    File.WriteAllText(Path.Combine(startup, "Main.code"), "Terminal.sendLine(123);");
    var relative = Path.GetRelativePath(loose, startupFile);
    var localSolution = Path.Combine(loose, "My Solution.codesln");
    Project.Save(localSolution, new Solution([relative], relative));
    var solutionBuild = await Codec("build");
    Check(solutionBuild.Exit == 0 && Path.GetFileNameWithoutExtension(solutionBuild.Output.Trim().Split('\n')[^1]) == "Startup",
          "build prefers a local solution over a project");
    var solutionRun = await Codec("run");
    Check(solutionRun.Exit == 0 && solutionRun.Output.Trim() == "123", "run prefers the solution startup project");
    async Task CheckProjectCommands(string name, string executable)
    {
        var graph = await Codec("dependencies");
        Check(graph.Exit == 0 && graph.Output.Contains("[Project] " + name + " "), "dependencies discovers " + name);
        var rebuilt = await Codec("rebuild");
        Check(rebuilt.Exit == 0 && rebuilt.Output.Contains("[Built]") &&
              rebuilt.Output.Trim().Split('\n')[^1] == executable && File.Exists(executable), "rebuild forces compilation of " + name);
        var cleaned = await Codec("clean");
        Check(cleaned.Exit == 0 && !File.Exists(executable), "clean removes outputs for " + name);
    }
    var localExe = discovered.Output.Trim().Split('\n')[^1];
    await CheckProjectCommands("Startup", solutionBuild.Output.Trim().Split('\n')[^1]);
    Check(File.Exists(localExe), "solution clean leaves the unrelated local project intact");
    var second = Path.Combine(loose, "Second.codesln");
    File.Copy(localSolution, second);
    foreach (var command in new[] { "build", "run", "rebuild", "clean", "dependencies" })
    {
        var ambiguous = await Codec(command);
        Check(ambiguous.Exit != 0 && ambiguous.Output.Contains($"codec {command} <file.codesln>"),
              command + " rejects ambiguous solutions even with a single project");
    }
    var explicitRun = await Codec("run", "My Project.codeproj");
    Check(explicitRun.Exit == 0 && explicitRun.Output.Trim() == "Hello, World!", "explicit project overrides discovery");
    File.Delete(second);
    File.Delete(localSolution);
    await CheckProjectCommands("Discovered", localExe);
    Project.Save(Path.Combine(loose, "Other.codeproj"), new Project("Other"));
    var ambiguousProject = await Codec("build");
    Check(ambiguousProject.Exit != 0 && ambiguousProject.Output.Contains("Multiple .codeproj"),
          "build requires a project path when multiple projects exist");
    var ambiguousRun = await Codec("run");
    Check(ambiguousRun.Exit != 0 && ambiguousRun.Output.Contains("codec run <file.codeproj>"),
          "run requires an explicit path for multiple projects");
    File.WriteAllText(helper, "invalid");
    var direct = await Codec("Hello.code");
    var binary = Path.Combine(loose, OperatingSystem.IsWindows() ? "Hello.exe" : "Hello");
    Check(direct.Exit == 0 && direct.Output.Trim() == binary &&
          (await Processes.Run(loose, binary)).Output.Trim() == "Hello, World!", "single file ignores siblings");
    File.WriteAllText(hello, Project.Template);
    var standard = await Codec("run", "Hello.code");
    Check(standard.Exit == 0 && standard.Output.Trim() == "Hello, World!", "infer Standard and rebuild");
    File.WriteAllText(hello, "print();");
    File.WriteAllText(helper, "void print() { Terminal.sendLine(\"multi\"); }");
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
    File.WriteAllText(Path.Combine(dir, "Program.code"), "let a = new A(); a.greet(\"quote: \\\" hello\");");
    Directory.CreateDirectory(Path.Combine(dir, "nested"));
    var other = Path.Combine(dir, "nested", "Z.code");
    File.WriteAllText(other, "class A { void greet(string s) { say(s); } } void say(string x) { Terminal.sendLine(x); }");
    await Native(project, "quote: \" hello");
    File.AppendAllText(other, "\nMissing();");
    try { await Project.Build(project); throw new Exception("Invalid project built"); }
    catch (InvalidDataException e) { Check(e.Message.Contains(other + "(2,1)"), "multiple top-level files diagnosed"); }
    foreach (var bad in new[] { "Missing();", "Terminal.sendLine(;", "@", "class X {} class X {}" })
        Check(new Compilation([("bad.code", bad)], "Freeball", "bad").Errors.Count > 0, "reject " + bad);

    async Task<string> RunInput(string program, string input, string prompt = "", params string[] options)
    {
        var info = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            WorkingDirectory = loose, UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { cli, "run", program }.Concat(options)) info.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(info)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var errors = process.StandardError.ReadToEndAsync();
            var prefix = new char[prompt.Length];
            if (prompt.Length > 0)
            {
                int count = await process.StandardOutput.ReadBlockAsync(prefix.AsMemory(), timeout.Token);
                if (count != prompt.Length || new string(prefix) != prompt)
                    throw new Exception("Expected flushed prompt. " + await errors);
            }
            var output = process.StandardOutput.ReadToEndAsync();
            await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0) throw new Exception(await errors);
            return (await output).Replace("\r\n", "\n");
        }
        finally { if (!process.HasExited) process.Kill(true); }
    }

    File.WriteAllText(hello, """
        Terminal.send("Name? ");
        let name = Terminal.receiveLine();
        Terminal.sendLine("Hello, " + name + "!");
        Terminal.sendLine("[" + Terminal.receiveLine() + "]");
        int ch = Terminal.receive();
        if (ch == 'X') { Terminal.send("ok"); }
        Terminal.sendLine(Terminal.receiveLine());
        if (Terminal.receive() == -1) { Terminal.sendLine("EOF"); }
        if (Terminal.receiveLine() == "") { Terminal.sendLine("empty"); }
        """);
    var response = await RunInput(hello, "Ada\r\n\nXyz", "Name? ");
    Check(response == "Hello, Ada!\n[]\nokyz\nEOF\nempty\n", "prompt, CRLF, empty line, byte input, final line and EOF");
    File.WriteAllText(hello, "Terminal.send(Terminal.receiveLine());");
    string longLine = new string('x', 65536) + "λ";
    Check(await RunInput(hello, longLine + "\n") == longLine, "grow input buffer and preserve UTF-8");

    File.WriteAllText(hello, """
        int x = Numbers.Inner.add(7, 2);
        x = x * 3 - 1;
        long bigger = 5000000000L + x;
        float f = 2.5f;
        double d = average(f, 4);
        char letter = 'A';
        bool valid = d == 3.25;
        if (valid) {
            if (bigger == 5000000026L) {
                if (letter + x / 2 == 78) { show("pass", "!"); }
            }
        }
        """);
    File.WriteAllText(helper, """
        namespace Numbers {
            namespace Inner { int add(int a, int b) { return a + b; } }
            double average(double a, int b) { return (a + b) / 2; }
        }
        namespace Output { global void show(string a, string b) { Terminal.sendLine(a + b); } }
        """);
    var typed = await Codec("run", hello, helper, "--emit-ir");
    Check(typed.Exit == 0 && typed.Output.Trim() == "pass!", "typed operations, parameters, return, nested and global references");
    var ir = File.ReadAllText(binary + ".ll");
    Check(ir.Contains("fpext float") && ir.Contains("add i64") && !ir.Contains("@getchar"),
        "typed LLVM and transitive reachability");

    var customDir = Directory.CreateDirectory(Path.Combine(root, "Replacement")).FullName;
    var original = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "StandardLibrary", "Terminal.code"));
    File.WriteAllText(Path.Combine(customDir, "Echo.code"), original.Replace("namespace Terminal", "namespace Echo"));
    File.WriteAllText(hello, """
        Echo.send("Echo> ");
        string answer = Echo.receiveLine();
        if (Echo.receive() == -1) { Echo.sendLine(answer); }
        """);
    var replacement = await RunInput(hello, "custom\n", "Echo> ", "--stdlib", customDir);
    Check(replacement == "custom\n", "replace all four terminal operations without recompiling codec");
    Check((await Codec("--no-stdlib",hello)).Exit != 0, "no implicit library symbols");

    File.WriteAllText(hello, """
        extern "absent.dll" cdecl "unused" void unused();
        void unreachable() { unused(); }
        int square(int n) { return n * n; }
        int value = square(6);
        """);
    var plain = await Codec("run", "--emit-ir", "--no-stdlib", hello);
    ir = File.ReadAllText(binary + ".ll");
    Check(plain.Exit == 0 && !ir.Contains("declare ") && !ir.Contains("unused") && !ir.Contains("unreachable"),
        "native execution without standard library or dead dependencies");

    File.WriteAllText(hello, """
        namespace Models {
            class Example {
                int compute(int n) {
                    if (n <= 1) { return 1; }
                    return n * compute(n - 1);
                }
            }
        }
        let model = new Models.Example();
        if (model.compute(5) == 120) { Terminal.sendLine(message()); }
        """);
    File.WriteAllText(helper, """
        namespace Models { string message() { return struct.label(); } }
        namespace struct { string label() { return "recursive"; } }
        """);
    var recursive = await Codec("run", hello, helper);
    Check(recursive.Exit == 0 && recursive.Output.Trim() == "recursive", "recursive class method, split namespace and reserved scope");

    var winDir = Directory.CreateDirectory(Path.Combine(root,"Win")).FullName;
    var winProject = Path.Combine(winDir, "Win.codeproj");
    Project.Save(winProject,new Project("Dll", "Freeball", "win-x64"));
    File.WriteAllText(Path.Combine(winDir,"Test.code"), """
        extern "kernel32.dll" win64 "GetCurrentProcessId" int processId();
        extern "absent.dll" stdcall "missing" int missing();
        double half = 1.0 / 2;
        if (half == 0.5) {
            if (processId() != 0) { Terminal.sendLine("DLL"); }
        }
        """);
    var winExe = await Project.Build(winProject);
    var image = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(winExe));
    Check(image.Contains("GetCurrentProcessId") && !image.Contains("absent.dll"), "link only reachable DLL exports");
    if (OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("CODE_WINE") is not null)
    {
        var dll = OperatingSystem.IsWindows() ? await Processes.Run(winDir,winExe)
            : await Processes.Run(winDir,Environment.GetEnvironmentVariable("CODE_WINE")!,winExe);
        Check(dll.Exit == 0 && dll.Output.Trim() == "DLL","execute Windows x64 external call");
    }
    else Console.WriteLine("SKIP Windows execution (set CODE_WINE to wine64)");

    File.WriteAllText(hello, """
        class Calculator { int twice(int x) { return x * 2; } }
        string digits() { return "42"; }
        Calculator original = new Calculator();
        let copy = (original);
        let count = copy.twice(20);
        let two = 2;
        count = count + two;
        string label = "007";
        let text = label;
        let result = digits();
        if (count == 42) { Terminal.sendLine(text + ":" + result); }
        """);
    var inferred = await Codec("run", hello);
    Check(inferred.Exit == 0 && inferred.Output.Trim() == "007:42", "let infers receivers, returns and typed variables");

    File.WriteAllText(hello, """
        string asText() { let n = "42"; return n + "1"; }
        int asNumber() { let n = 42; return n + 1; }
        if (asNumber() == 43) { Terminal.sendLine(asText()); }
        """);
    var quoting = await Codec("run", hello);
    Check(quoting.Exit == 0 && quoting.Output.Trim() == "421", "quoted 42 concatenates and unquoted 42 adds");

    var literals = new Compilation([("types.code", """
        let a = 42;
        let b = 2147483648;
        let c = -3.25f;
        let d = 3.25;
        let e = true;
        let f = 'x';
        let g = "hello";
        let h = null;
        let i = "3.5";
        let j = "999999999999999999999999";
        let k = 1 + 2L;
        let l = 2.5f;
        """)], "Freeball", "types");
    Check(literals.Errors.Count == 0 && literals.Entry.Slots.Select(s => s.Type.Tag).SequenceEqual(
        new[] { Kind.Int, Kind.Long, Kind.Float, Kind.Double, Kind.Bool, Kind.Char, Kind.String,
                Kind.Ptr, Kind.String, Kind.String, Kind.Long, Kind.Float }), "let infers literal and expression types");

    // Compile native programs from independent files to exercise forward type lookup.
    var objectDir = Directory.CreateDirectory(Path.Combine(root, "Objects")).FullName;
    var objProject = Path.Combine(objectDir,"Object.codeproj");
    var app = Path.Combine(objectDir, "App.code");
    var types = Path.Combine(objectDir, "Types.code");
    Project.Save(objProject,new Project("Object"));
    File.WriteAllText(app, """
        class Program {
            Sample first = new Sample(8);
            Sample second = new Sample();
            Holder box = new Holder();
            int constructed;
            Program() { constructed = first.number; }
            void main() {
                if (constructed != 8 || first == second || second.number != 3) { return; }
                if (second.child != null || second.address != null || second.name != "") { return; }
                let alias = first;
                alias.advance();
                if (first.number != 9 || second.number != 3) { return; }
                Sample saved = box.set(alias);
                let inferred = pass(saved);
                box.item = second;
                second.child = inferred;
                second.child.number += 2;
                if (first.number != 11 || box.item != second || first != inferred) { return; }
                if (first.self() != alias || new Sample() == new Sample()) { return; }
                if (second.flag || second.small != 'X' || second.big != 5000000000L) { return; }
                if (second.single != 1.25f || second.real != 2.5) { return; }
                first.name = "first" + "!";
                let old = first.name;
                first.name = "changed";
                first = null;
                if (old == "first!" && alias.name == "changed") { Terminal.sendLine("objects"); }
            }
        }
        Sample pass(Sample x) { return x; }
        """);
    File.WriteAllText(types, """
        class Holder {
            Sample item;
            Sample set(Sample value) { item = value; return item; }
        }
        class Sample {
            bool flag;
            long big = 5000000000L;
            char small = 'X';
            int number = 3;
            float single = 1.25f;
            double real = 2.5;
            Pointer address;
            string name;
            Sample child;
            Sample() {}
            Sample(int number) { this.number = number; }
            void advance() { number++; }
            Sample self() { return this; }
        }
        """);
    await Native(objProject, "objects");
    var nativeObjects = await Project.Build(objProject,options:new BuildOptions(EmitIr:true));
    var objectIr = File.ReadAllText(nativeObjects + ".ll");
    Check(objectIr.Contains("%class.main.Sample = type { i1, i64, i8, i32, float, double, ptr, ptr, ptr }")
        && objectIr.Split("define internal void @code.main.Sample.advance(ptr %p0)").Length == 2
        && objectIr.Contains("getelementptr %view.main.Sample"), "one shared implementation and native mixed-width field layout");
    async Task WindowsObjects(string expected,string defaultSpace="main")
    {
        Project.Save(objProject,new Project("Object",Target:"win-x64",Optimize:true,DefaultNamespace:defaultSpace));
        var objectPe = await Project.Build(objProject);
        using (var reader = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(objectPe)))
            Check(!reader.HasMetadata && reader.PEHeaders.CorHeader == null &&
                reader.PEHeaders.CoffHeader.Machine == System.Reflection.PortableExecutable.Machine.Amd64,
                "object executable is x64 with no CLR header");
        if (OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("CODE_WINE") != null)
        {
            var result = OperatingSystem.IsWindows() ? await Processes.Run(objectDir,objectPe) :
                await Processes.Run(objectDir,Environment.GetEnvironmentVariable("CODE_WINE")!,objectPe);
            Check(result.Exit == 0 && result.Output.Trim().ReplaceLineEndings("\n") == expected, "execute Windows object model " + expected);
        }
    }
    await WindowsObjects("objects");

    File.WriteAllText(hello, """
        class Tracker {
            int hits;
            bool touch() { hits++; return true; }
            Tracker get() { hits++; return this; }
        }
        let t = new Tracker();
        bool skip = false && t.touch() || true || t.touch();
        if (!skip || t.hits != 0) { return; }
        if (true && (false || t.touch())) { t.get().hits += 2; }
        if (t.hits != 4) { return; }
        int sum = 0;
        for (let i = 0; i < 10; ++i) {
            if (i == 1) { continue; }
            if (i == 5) { break; }
            sum += i;
        }
        int j = 0;
        do {
            j++;
            if (j == 2) { continue; }
            sum++;
        } while (j < 3);
        if (sum != 11 || j != 3) { return; }
        sum -= 1;
        sum *= 4;
        sum /= 2;
        sum %= 7;
        let old = sum--;
        if (old == 6 && --sum == 4) { Terminal.sendLine("control"); }
        """);
    var flow = await Codec("run",hello);
    Check(flow.Exit == 0 && flow.Output.Trim() == "control", "short circuit, single evaluation, loops and updates");

    File.WriteAllText(hello, """
        namespace Left { class Item { string text = "left" + "!"; } }
        class Box { Left.Item item = new Left.Item(); }
        Left.Item make() { return new Box().item; }
        let a = make();
        string text = make().text;
        a.text += "?";
        if (text == "left!" && a.text == "left!?") { Terminal.sendLine("temporary"); }
        """);
    var tempObject = await Codec("run",hello);
    Check(tempObject.Exit == 0 && tempObject.Output.Trim() == "temporary", "retain fields beyond temporary receivers");

    File.WriteAllText(app, """
        class Program {
            API.Contract saved;
            API.Contract make() { return new Diamond(7); }
            string read(API.Contract c) { return c.describe(); }
            void main() {
                let d = new Diamond(5);
                Root a = d.left;
                Root b = d.right;
                if (a != b || b != d || a.n != 5 || b.n != 6) { return; }
                d.left.n++;
                b.n++;
                if (a.n != 6 || b.n != 7 || a.describe() != "both") { return; }
                if (d.left.describe() != "left!" || d.right.describe() != "root") { return; }
                if (d.pick(1) != 1 || d.pick("a") != 2) { return; }
                saved = make();
                if (saved.describe() != "both" || read(d) != "both") { return; }
                API.Contract sibling = new Joined();
                if (sibling.describe() == "root") { Terminal.sendLine("branches"); }
            }
        }
        class Diamond : Left as left, Right as right, API.Contract {
            Diamond(int n) : Left(n), Right(n + 1) {}
            string describe() { return "both"; }
        }
        """);
    File.WriteAllText(types, """
        namespace API { class Contract { string describe(); } }
        class Root {
            int n;
            Root(int n) { this.n = n; }
            string describe() { return "root"; }
        }
        class Left : Root {
            Left(int x) : Root(x) {}
            string describe() {
                if (base.describe() == "root" && base.n == 6) { return "left!"; }
                return "bad";
            }
            int pick(int x) { return 1; }
        }
        class Right : Root {
            Right(int x) : Root(x) {}
            int pick(string x) { return 2; }
        }
        class Joined : API.Contract, Root { Joined() : Root(0) {} }
        """);
    Project.Save(objProject,new Project("Object"));
    await Native(objProject, "branches");
    await WindowsObjects("branches");

    File.WriteAllText(hello, """
        class Trace { string text; }
        class A {
            A(Trace t) { t.text += "A"; }
            void unused() { dead(); }
        }
        class B { B(Trace t) { t.text += "B"; } }
        class C : A, B { C(Trace t) : B(t), A(t) { t.text += "C"; } }
        extern "absent" cdecl "dead" void dead();
        let t = new Trace();
        new C(t);
        C empty = null;
        B other = empty;
        if (other == null) { Terminal.sendLine(t.text); }
        """);
    var order = await Codec("run", hello, "--emit-ir");
    Check(order.Exit == 0 && order.Output.Trim() == "ABC" && !File.ReadAllText(binary + ".ll").Contains("@dead"),
        "construct branches once in declaration order, preserve null and prune unused virtual dependencies");

    File.WriteAllText(types, """
        namespace Foo {
            public public class Bar : Middle, Talker {
                public def say as talk;
                string talk() { return "talk"; }
                int sum() { return steps + words; }
            }
            global string format(int n) { return "bad"; }
        }
        namespace Other {
            class Bar {}
            global string format(string s) { return s; }
        }
        public protected class Walker {
            int steps = 3;
            public string walk() { return "walk"; }
        }
        class Middle : Walker {}
        class Talker { protected int words = 4; string talk(); }
        class Networked : Foo.Bar {}
        struct Box { Both item; }
        global def Both as Walker & Talker;
        global def Print as Terminal.sendLine;
        class Cat { int n; string sound() { return "cat"; } }
        class Dog { int n; void extra() {} string sound() { return "dog"; } }
        """);
    File.WriteAllText(app, """
        def Bar as F.Bar;
        def F as Foo;
        Both make() { return new Bar(); }
        string local(Walker & !Networked item) { return item.walk(); }
        string describe(Walker | Talker item) {
            if (item is Walker & Talker && item is !Networked) {
                Walker w = item;
                if (w == item) { return local(item) + item.talk(); }
            }
            return "";
        }
        string sound(Cat | Dog pet) { pet.n = 1; if (pet.n == 1) { return pet.sound(); } return ""; }
        class Program {
            void main() {
                let b = new Box();
                b.item = make();
                let x = new Bar();
                if (x.sum() != 7 || x.say() != "talk") { return; }
                if (describe(b.item) != "walktalk" || describe(new Networked()) != "") { return; }
                Walker w = new Networked();
                if (!(w is Networked) || w is (Walker | Talker) & !Networked) { return; }
                if (w is Walker | Talker & !Networked) {
                    if (sound(new Cat()) + sound(new Dog()) == "catdog") { Show(format(message)); }
                }
                def Show as Print;
                def message as "constraints";
            }
        }
        """);
    Project.Save(objProject,new Project("Object",DefaultNamespace:"Demo.App"));
    await Native(objProject,"constraints");
    await WindowsObjects("constraints","Demo.App");

    File.WriteAllText(hello, """
        class Root { int n; }
        class Left : Root {}
        class Right : Root {}
        class Diamond : Left as left, Right as right {}
        void select(Left | Right value) {
            if (value is Diamond) {
                value.left.n = 4;
                if (value.left.n != value.right.n) { Terminal.sendLine("separate"); }
            }
        }
        select(new Diamond());
        """);
    var selected = await Codec("run",hello);
    Check(selected.Exit==0 && selected.Output.Trim()=="separate","explicit diamond branch after narrowing");

    File.WriteAllText(hello, """
        namespace Hidden { private class Symbol {} }
        namespace Visible { class Symbol { int read() { return 10; } } }
        namespace Tools {
            class Value { int number = 5; }
            global def CreateType as Value;
            global def Read as Visible.Symbol.read;
        }
        namespace main.Tools { class Value { int number = 2; } }
        class Value { int number = 1; }
        class Program {
            private int choose(int x) { return 0; }
            public int choose(long x) { return 1; }
            void main() {
                let a = new CreateType();
                if (a.number == 5 && new Symbol().Read() == 10) { Terminal.sendLine("scopes"); }
            }
        }
        """);
    var scoped = await Codec("run",hello);
    Check(scoped.Exit==0 && scoped.Output.Trim()=="scopes","alias declaration scope, method receiver and accessible suffix lookup");

    foreach (var own in new[]{"public","private","protected","global"})
    foreach (var contents in new[]{"public","private","protected","global"})
    {
        var source = $"namespace Outer {{ {own} {contents} class C {{ void f() {{}} }} }} new Outer.C().f();";
        var errors = new Compilation([("visibility.code",source)],"Freeball","visibility").Errors;
        bool allowed = (own is "public" or "global") && (contents is "public" or "global");
        Check(allowed ? errors.Count==0 : errors.Any(e=>e.Message.Contains("Inaccessible")),
            $"visibility {own} {contents}");
    }
    var nested = new Compilation([("nested.code","""
        private protected namespace Outer {
            namespace Inner {
                public class A { int n; }
                public class B : A { public int read() { return n; } }
            }
            global int read() { return new Inner.B().read(); }
        }
        read();
        """)],"Freeball","nested");
    Check(nested.Errors.Count==0,"protected namespace preserves protected content default");

    static string Fixture(string name,[System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!,name);
    File.WriteAllText(app,File.ReadAllText(Fixture("Collections.code")));
    File.WriteAllText(types,"");
    Project.Save(objProject,new Project("Object"));
    await Native(objProject,"collections");
    await WindowsObjects("collections");

    File.WriteAllText(app, """
        struct Point {
            int x;
            int y = 7;
            string text;
            Point() { text = "constructed" + "!"; }
        }
        struct Line { Point start; Point end; }
        class Program {
            int order;
            int next() { order++; return order; }
            void main() {
                let lines = [new Line {
                    end = new Point { y = next(), x = next() },
                    start = new Point { x = next() + 1, text = "updated" }
                }];
                let alias = lines[0].end;
                if (alias.y != 1 || alias.x != 2 || order != 3) { return; }
                alias.x++;
                if (lines[0].end.x != 3 || alias.text != "constructed!") { return; }
                if (lines[0].start.y != 7 || lines[0].start.x != 4) { return; }
                let names = new List<string>();
                foreach (line in lines) { names.add(line.start.text); }
                foreach (string name in names) { if (name != "updated") { return; } }
                foreach (name in names) { Terminal.sendLine(name); }
            }
        }
        """);
    Project.Save(objProject,new Project("Object"));
    await Native(objProject,"updated");
    await WindowsObjects("updated");

    File.WriteAllText(app,File.ReadAllText(Fixture("Phase7.code")));
    Project.Save(objProject,new Project("Object"));
    await Native(objProject,"phase7");
    await WindowsObjects("phase7");

    File.WriteAllText(app, File.ReadAllText(Fixture("Formatting.code")));
    Project.Save(objProject, new Project("Object"));
    const string formatted = "true 42 -9223372036854775808 1.25 3.14159 Ready|false\nX\n42\n5000000000\n0.5\n3.14159\nDone\nCount: 42, Ready, false";
    await Native(objProject, formatted);
    await WindowsObjects(formatted);

    File.WriteAllText(app, File.ReadAllText(Fixture("Phase81.code")));
    Project.Save(objProject, new Project("Object"));
    await Native(objProject, "phase81");
    await WindowsObjects("phase81");

    File.WriteAllText(app, File.ReadAllText(Fixture("Phase9.code")));
    Project.Save(objProject, new Project("Object", Optimize:true));
    await Native(objProject, "phase9-ok");
    await WindowsObjects("phase9-ok");

    File.WriteAllText(hello, """
        let args = Environment.getArguments();
        if (args.length == 2 && args[0] == "two words" && args[1] == "--flag" &&
            File.exists(Environment.getExecutablePath())) { Environment.exit(23); }
        """);
    var forwarded = await Codec("run","Hello.code","--","two words","--flag");
    Check(forwarded.Exit == 23, "Freeball arguments preserve boundaries and exit code");

    File.WriteAllText(hello, """
        try { throw new IOException("unhandled test"); }
        finally { Terminal.sendLine("cleanup"); }
        """);
    var escaped = await Codec("run","Hello.code");
    Check(escaped.Exit == 1 && escaped.Output.StartsWith("cleanup") &&
          escaped.Output.Contains("Unhandled IOException: unhandled test") && escaped.Output.Contains("Hello.code:1:"),
          "unhandled exception identifies the original throw after cleanup");
    foreach (var (invalid, diagnostic) in new[] {
        ("let invalid = new Atomic<string>(\"unsafe\");", "native integer scalar"),
        ("string text = 42;", "Expected String"),
        ("int number = \"42\";", "Expected Int"),
        ("void requireText(string value) {} requireText(42);", "Expected String"),
        ("Terminal.sendLine([1,2]);", "Expected enumeration"),
        ("throw new Exception(\"stop\"); Terminal.sendLine(1);", "Unreachable statement"),
        ("throw;", "Rethrow"),
        ("try {} catch (int n) {}", "Catch type"),
        ("try {} catch (Exception e) {} catch (IOException e) {}", "Unreachable catch"),
        ("let op = (int n) => n; op();", "Wrong callback argument count")
    }) {
        File.WriteAllText(hello, invalid);
        var rejected = await Codec("Hello.code");
        Check(rejected.Exit != 0 && rejected.Output.Contains(diagnostic), "reject " + diagnostic);
    }

    // Check exact bytes in CODE before any console text-mode conversion.
    string raw = "   \"quotes\" \\n // /* untouched */\r\n\r\n\tlet x = 3; <<EOF  \n";
    File.WriteAllText(hello,
        "// <<DATA as ignored\n/*\n<<DATA as ignored\n*/\n"+
        "<<DATA as payload\r\n"+raw+"  <<EOF  \r\n"+
        "<<DATA as empty\n<<EOF\n"+
        "void verify() {\n  <<DATA as local\nraw\n  <<EOF\n"+
        "if (payload == "+System.Text.Json.JsonSerializer.Serialize(raw,new System.Text.Json.JsonSerializerOptions {
            Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        })+" && local == \"raw\\n\" && empty == \"\") { Terminal.sendLine(\"<<DATA as text\"); }\n}\nverify();");
    var embedded = await Project.BuildSources([hello]);
    File.Delete(hello);
    var dataResult = await Processes.Run(loose,embedded);
    Check(dataResult.Exit==0 && dataResult.Output.TrimEnd()=="<<DATA as text","raw blocks preserve whitespace, CRLF, comments, quotes and backslashes without a source file");

    async Task Failure(string exe,string type,string location,string[] details,string? launcher=null,params string[] options)
    {
        var start = new System.Diagnostics.ProcessStartInfo(launcher??exe) {
            WorkingDirectory=loose,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true
        };
        foreach(var option in options) start.ArgumentList.Add(option);
        if(launcher!=null) start.ArgumentList.Add(exe);
        using var process=System.Diagnostics.Process.Start(start)!;
        var stdout=process.StandardOutput.ReadToEndAsync();
        var stderr=process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string error=await stderr;
        Check(process.ExitCode==1 && await stdout=="X" && error.Contains("Runtime error: "+type)
            && error.Contains(location) && details.All(error.Contains),"native diagnostic "+type+" at "+location+" "+string.Join(", ",details));
    }
    const string prefix = "extern \"msvcrt.dll\" \"libc.so.6\" cdecl \"putchar\" int emit(int c);\nemit(88);\n";
    foreach (var (failure,kind,details) in new (string,string,string[])[] {
        ("let a = new int[-1];","InvalidArrayLength",["Array length: -1"]),
        ("let a = [1,2,3]; let n = a[100];","IndexOutOfBounds",["Index: 100","Array length: 3"]),
        ("let a = [1,2]; a[-1] = 0;","IndexOutOfBounds",["Index: -1","Array length: 2"]),
        ("class A { int n; } A a = null; let n = a.n;","NullReference",["null reference"]),
        ("int[] a = null; let n = a.length;","NullReference",["null reference"]),
        ("long n = -5000000000L / 0;","DivisionByZero",["Dividend: -5000000000","Divisor: 0"]),
        ("int n = 9 % 0;","DivisionByZero",["Dividend: 9"]),
        ("int n = (-2147483647 - 1) / -1;","IntegerOverflow",["signed quotient"]),
        ("runtimeError(\"InvalidInput\",\"Expected a number.\",\"Position\",42);","InvalidInput",["Expected a number.","Position: 42"]),
        ("let a = new List<int>(); a.add(1); let n = a[1];","IndexOutOfBounds",["Index: 1","Count: 1","Collections.code:"]),
        ("let a = new List<int>(); a[-1] = 1;","IndexOutOfBounds",["Index: -1","Count: 0"]),
        ("new Stack<int>().pop();","EmptyStack",["empty stack"]),
        ("new Queue<string>().peek();","EmptyQueue",["empty queue"]),
        ("let d = new Dictionary<int,string>(); let n = d[42];","KeyNotFound",["dictionary"]),
        ("let d = new Dictionary<string,int>(); d.add(\"x\",1); d.add(\"x\",2);","DuplicateKey",["already contains"])
    })
    {
        File.WriteAllText(hello,prefix+failure);
        var exe = await Project.BuildSources([hello],options:new BuildOptions(NoStdlib:!failure.Contains("List<")&&!failure.Contains("Stack<")&&!failure.Contains("Queue<")&&!failure.Contains("Dictionary<")));
        await Failure(exe,kind,"Hello.code:3:",details);
    }
    if(OperatingSystem.IsLinux() && File.Exists("/usr/bin/prlimit"))
    {
        File.WriteAllText(hello,prefix+"let a = new long[10000000];");
        var exe=await Project.BuildSources([hello],options:new BuildOptions(NoStdlib:true));
        await Failure(exe,"AllocationFailure","Hello.code:3:9",["Bytes: 80000024"],"/usr/bin/prlimit","--as=16777216","--");
    }
    if(OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("CODE_WINE")!=null)
    {
        File.WriteAllText(app,prefix+"let a = [1];\na[-2] = 4;");
        Project.Save(objProject,new Project("Object","Freeball","win-x64",Optimize:true));
        var exe=await Project.Build(objProject,options:new BuildOptions(NoStdlib:true));
        await Failure(exe,"IndexOutOfBounds","App.code:4:1",["Index: -2","Array length: 1"],
            OperatingSystem.IsWindows()?null:Environment.GetEnvironmentVariable("CODE_WINE"));
    }

    foreach (var (source, diagnostic) in new[] {
        ("native struct Mixed { string text; } int x=0;", "Managed field"),
        ("native struct Cycle { Cycle field; } int x=0;", "Recursive native layout"),
        ("native(3) struct X { int i; } int x=0;", "packing"),
        ("native struct X { int i[0]; } int x=0;", "array length"),
        ("native struct X { int i; } let n=offsetof(X, a);", "Unknown native field"),
        ("int x=0; atomicLoad(ref x, 3);", "Invalid memory order"),
        ("int x=0; atomicStore(ref x, 2, 2);", "Invalid memory order"),
        ("int x=0; atomicAdd(ref x, 2, 9);", "Invalid memory order"),
        ("int x=0; atomicFence(1);", "Invalid memory order"),
        ("int x=0; atomicIncrement(x);", "requires ref"),
        ("int x=0; atomicStore(ref x, true);", "Expected Int"),
        ("ptr p = null;", "Unknown type"),
        ("int* p = null;", "Unknown variable int"),
        ("int n=1; let p=&n;", "extraneous input '&'"),
        ("int n=1; let p=@n; let x=*p;", "extraneous input '*'"),
        ("Pointer p=null; let n=p.value;", "Cast Pointer"),
        ("Pointer p=null; let n=p[0];", "typed Pointer"),
        ("Pointer<string> p=null;", "unmanaged"),
        ("let n=int(2.5);", "explicit casts"),
        ("let n=nativeCast<Pointer>(1L);", "explicit casts"),
        ("let n=2; n.toString();", "Expected class receiver"),
        ("let p=(Pointer)true;", "Unsupported cast"),
        ("int f(ref int x) { return ref x; } int n=0; f(ref n);","ref"),
        ("void f(ref int x) {} let g=f; g(1);","Incompatible ref"),
        ("void f(ref Pointer<int> p) { int n=1; p=@n; } Pointer<int> p=null; f(ref p);","borrowed"),
        ("void f(ref int x) {} f(ref 3);","writable"),
        ("void f(ref int x) {} int n=1; f(ref n+1);","ref"),
        ("void f(ref long x) {} int n=1; f(ref n);","Incompatible ref"),
        ("void f(ref int x) {} f(3);","Incompatible ref"),
        ("void f(int x) {} int n=1; f(ref n);","Incompatible ref"),
        ("void f(ref int x) { let g=()=>x; } int n=1; f(ref n);","Cannot capture"),
        ("void f(ref int x) { let p=@x; } int n=1; f(ref n);","Address requires"),
        ("class A {} class B {} let a=new A(); let b=(B)a;", "Impossible cast"),
        ("class A {} class B:A {} class C:A {} class D:B,C {} let a=(A)new D();","Ambiguous"),
        ("int x=1; Pointer<short> p=@x;", "Expected Pointer<Short>"),
        ("Pointer<int> bad(){ int n=1; let p=@n; return p; } bad();","borrowed"),
        ("class C { int value; } let c=new C(); let p=@c.value;", "Address requires"),
        ("int n=0; let p=@n; let f=()=>n;", "Cannot capture"),
        ("let a=[1]; let p=@a[0];","Address requires"),
        ("native cdecl (string)->int callback=null;", "scalar ABI"),
        ("int f(int x){return x;} let cb=nativeCallback<native cdecl (int)->double>(f);","Expected"),
        ("foreach (let n in [1]) {}", "Omit let"),
        ("int n = 1; foreach (n in [1]) {}", "Duplicate iteration variable"),
        ("void f(int x) { foreach (int x in [1]) {} } f(1);", "Duplicate iteration variable"),
        ("class C { int x; void f() { foreach (x in [1]) {} } } new C().f();", "Duplicate iteration variable"),
        ("foreach (n in [1]) {} n = 3;", "Unknown variable"),
        ("class A {} let a = new A {};", "requires a struct"),
        ("struct P { int x; } let p = new P { y=1 };", "Unknown field"),
        ("struct P { int x; } let p = new P { x=1, x=2 };", "Duplicate field initializer"),
        ("struct P { int x; } let p = new P { x=true };", "Expected Int"),
        ("struct P { private int x; } let p = new P { x=1 };", "Inaccessible"),
        ("<<DATA as block\nmissing end", "Unterminated data block"),
        ("<<DATA as 123bad\n<<EOF\n", "Invalid data identifier"),
        ("<<DATA as same\n<<EOF\n<<DATA as same\n<<EOF\n", "Duplicate"),
        ("<<DATA as text\n<<EOF\ntext = \"other\";", "writable"),
        ("class Box<T> { T x; } Box<string> b = new Box<int>();","Expected"),
        ("class Box<T> {} let b = new Box<int,string>();","Invalid generic"),
        ("class Box<T> {} let b = new Box();","Cannot infer"),
        ("class Grow<T> { Grow<T[]> next; } let g = new Grow<int>();","Recursive generic"),
        ("class A {} class B {} class G<T : A> {} let g = new G<B>();","constraint"),
        ("class A {} class B : A {} class G<T : A & !B> {} let g = new G<A>();","constraint"),
        ("class G<T> { void f(T t) { t.bad(); } } new G<int>();","Expected class receiver"),
        ("T first<T>(T a,T b) { return a; } first(1,true);","Cannot infer"),
        ("int[] a = [1, false];","Expected Int"),
        ("let a = [];","Cannot infer"),
        ("let a = [1]; a.length = 0;","writable"),
        ("let a = [1]; let n = a[true];","Expected Int"),
        ("class X { private int get(int n) { return n; } } let x = new X()[1];","Inaccessible"),
        ("enum Game { On, Off } Game g = 1;","Expected"),
        ("enum Game { On, Off } let g = Game.Bad;","Unknown enum member"),
        ("enum Game { On, Off } enum Other { On } Game g = Other.On;","Expected"),
        ("switch(1){ case 1: case 1: int n = 1; }","Duplicate case"),
        ("enum E { A=1, B=1 } switch(E.A){case E.A: case E.B: int n = 1;}","Duplicate case"),
        ("class A { private A() {} } new A();", "Inaccessible constructor"),
        ("namespace N { private class Foo {} } new N.Foo();", "Inaccessible"),
        ("class A {} class B {} void f(A a) {} void g(A | B x) { if (x is A) { if (true) { x = new B(); } f(x); } } g(null);", "Expected"),
        ("class A {} class B : A {} void f(B & !A b) {} f(null);", "Contradictory"),
        ("class A {} class B {} void f(A & B b) {} f(new A());", "Expected"),
        ("class A {} class B : A {} void f(A & !B a) {} A x = new B(); f(x);", "Expected"),
        ("class A { void f() {} } class B {} void g(A | B x) { x.f(); } g(new B());", "Unavailable"),
        ("class A { void f() {} } class B {} void g(A | B x) { if (x is A) { x = new B(); x.f(); } } g(new B());", "Unavailable"),
        ("class A { int n; } class B : A {} class C : A {} class D : B,C {} void g(B & C x) { A a = x; } g(new D());", "Ambiguous"),
        ("class A { global int n; } new A();", "Global field"),
        ("namespace N { private class Hidden {} global Hidden leak() { return null; } } leak();", "exposes inaccessible"),
        ("namespace N { private class Hidden {} global def Open as Hidden; } new Open();", "Inaccessible"),
        ("class A { private int n; } let n = new A().n;", "Inaccessible"),
        ("class A { private void f() {} public def expose as f; } new A().expose();", "Inaccessible"),
        ("def A as B; def B as A; int n = 0;", "Circular alias"),
        ("def A as missing; int n = 0;", "Invalid alias target"),
        ("def A as 1; def A as 2; int n = 0;", "Duplicate"),
        ("namespace A { global def M as 1; } namespace B { global def M as 2; } int n = 0;", "Duplicate global"),
        ("namespace A { class C {} } namespace B { class C {} } def T as C; int n = 0;", "Ambiguous"),
        ("class A { void f(); } class B { void f() {} } class C { void f() {} } class D : A, B, C {} new D();", "Ambiguous implementations"),
        ("class A {} class B {} class C : A, B { void f(A a) {} void f(B b) {} } let c = new C(); c.f(c);", "Ambiguous"),
        ("class A : B {} class B : A {}", "Circular inheritance"),
        ("class A { void f(); } class B : A {} new B();", "Unresolved contracts"),
        ("class A { int f(); } class B : A { void f() {} }", "Incompatible return"),
        ("class A { A(int x) {} } class B : A {}", "No matching constructor"),
        ("class A { int n; } class B { int n; } class C : A, B {} let x = new C().n;", "Ambiguous"),
        ("class A { void f() {} } class B { void f() {} } class C : A, B { void g() { base.f(); } }", "Ambiguous"),
        ("class A {} class B : A {} class C : A {} class D : B, C {} A a = new D();", "Ambiguous"),
        ("class A {} class B {} let a = new A(); a = new B();", "Expected main.A"),
        ("namespace N { class A {} } class A {} A a = new N.A();", "Expected main.A"),
        ("class A {} class B {} A make() { return new B(); } make();", "Expected main.A"),
        ("class A {} let a = new A(); a.nope = 1;", "Unknown field"),
        ("class A { void f() { missing = 1; } } new A().f();", "Unknown variable"),
        ("class A { A(int x) {} } let a = new A();", "No matching constructor"),
        ("class A { A(int x) {} } let a = new A(false);", "No matching constructor"),
        ("class A { A() {} A() {} } let a = new A();", "Duplicate constructor"),
        ("class A { int x; int x; } let a = new A();", "duplicate field"),
        ("class A { void f() { this = new A(); } } new A().f();", "Cannot assign this"),
        ("break;", "Expected enclosing loop"),
        ("continue;", "Expected enclosing loop"),
        ("for (int i = 0; i < 1; i++) {} i++;", "Unknown variable"),
        ("var old = 42;", "Use let"),
        ("void action() {} let x = action();", "Cannot store void"),
        ("let x = 1; x = false;", "Expected Int"),
        ("namespace A { void test() {} } namespace B { void test() {} } test();","Ambiguous"),
        ("namespace A { void test() {} } namespace A { int test() { return 1; } } A.test();","Duplicate"),
        ("namespace A { global void ping() {} } namespace B { global void ping() {} } ping();", "Duplicate global"),
        ("void test(int n) {} test(false);","Expected Int"),
        ("int test() { if (true) { return 1; } } test();","Missing return"),
        ("int x = 1; x = \"wrong\";","Expected Int"),
        ("int x = false + true;","Invalid operands"),
        ("void f() { missing(); } int x = 2;","Unknown symbol")
    })
    {
        var errors = new Compilation([("invalid.code",source)],"Freeball","invalid").Errors;
        Check(errors.Any(e => e.Message.Contains(diagnostic)), "diagnose " + diagnostic);
    }
}
finally { Directory.Delete(root, true); }
