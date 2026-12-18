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
    Check(literals.Errors.Count == 0 && literals.Entry.Slots.Select(s => s.Type).SequenceEqual(
        new[] { Kind.Int, Kind.Long, Kind.Float, Kind.Double, Kind.Bool, Kind.Char, Kind.String,
                Kind.Ptr, Kind.String, Kind.String, Kind.Long, Kind.Float }), "let infers literal and expression types");

    foreach (var (source, diagnostic) in new[] {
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
