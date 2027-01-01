using System.Numerics;
using System.Text.RegularExpressions;
using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

internal record HardwareBlock(string Text, List<Place> Cells, HashSet<string> Clobbers) : Step;

// Only validated spellings, register names, constants and generated labels reach LLVM.
internal static class X64
{
    internal enum Effect { Read, Write, Modify }
    internal static Effect Destination(string op) => op switch
    {
        "mov" => Effect.Write,
        "cmp" or "test" => Effect.Read,
        _ => Effect.Modify
    };
    internal record Register(string Family, int Width);
    internal static readonly Dictionary<string, Register> Registers = Build();
    static Dictionary<string, Register> Build()
    {
        Dictionary<string, Register> names = [];
        void Add(string wide, string dword, string word, string octet)
        {
            names[wide] = new(wide, 64);
            names[dword] = new(wide, 32);
            names[word] = new(wide, 16);
            names[octet] = new(wide, 8);
        }
        foreach (var letter in "abcd")
        {
            Add($"r{letter}x", $"e{letter}x", $"{letter}x", $"{letter}l");
            names[$"{letter}h"] = new($"r{letter}x", 8);
        }
        foreach (var name in new[] { "si", "di", "bp", "sp" })
            Add("r" + name, "e" + name, name, name + "l");
        for (int i = 8; i <= 15; i++) Add($"r{i}", $"r{i}d", $"r{i}w", $"r{i}b");
        return names;
    }

    internal static readonly HashSet<string> Branches = [
        "jmp","je","jne","jz","jnz","jc","jnc","ja","jae","jb","jbe",
        "jg","jge","jl","jle","jo","jno","js","jns","jp","jnp","jng","jnl"];
    internal static string Canonical(string op) => op switch
    {
        "move" => "mov",
        "noop" => "nop",
        "halt" => "hlt",
        "shfl" => "shl",
        "jump" => "jmp",
        "jmpc" => "jc",
        "jpnc" => "jnc",
        "jmpz" => "jz",
        "jpnz" => "jnz",
        "jmpe" => "je",
        "jpne" => "jne",
        "jmpg" => "jg",
        "jpng" => "jng",
        "jmpl" => "jl",
        "jpnl" => "jnl",
        _ => op
    };
}

public sealed partial class Compilation
{
    sealed partial class Binder
    {
        HardwareBlock BindHardware(HardwareContext node)
        {
            if (index.target.Arm) throw Fail(node,"BDSM-86/64 requires an x64 target");
            var lines = node.GetText().TrimEnd().Split('\n');
            var number = 0;
            BindingError Error(string why) => new(new(new(fn.At.File, node.Start.Line + number,
                lines[number].Length - lines[number].TrimStart().Length + 1), $"BDSM: {why} in '{lines[number].Trim()}'"));
            if (lines[0].Trim() != "<<BDSM" || lines[^1].Trim() != "<<EOF") throw Error("Invalid or unterminated block");
            List<string> code = [];
            HashSet<string> clobbers = ["memory", "flags"];
            List<Place> cells = [];
            Dictionary<string, int> offsets = [];
            HashSet<string> labels = [];
            Dictionary<string, int> jumps = [];
            const string id = @"[a-zA-Z_][a-zA-Z_0-9]*";
            static string Label(string name) => ".Lcode_${:uid}_" + name;

            (string Text, int Bits, bool Memory) Operand(string word, X64.Effect effect)
            {
                var reg = word.ToLowerInvariant();
                if (X64.Registers.TryGetValue(reg, out var view))
                {
                    if (view.Family is "rsp" or "rbp")
                        throw Error("Reserved stack or frame register");
                    // Reserve read-only names too, so LLVM cannot allocate
                    // a storage address in a register used by this block.
                    clobbers.Add(view.Family);
                    return ("%" + reg, view.Width, false);
                }
                if (!Regex.IsMatch(word, "^" + id + @"(\." + id + ")*$")) throw Error("Invalid operand " + word);
                var path = word.Split('.');
                Value value = Find(node, path[0]) ?? throw Error("Unknown register or variable " + word);
                foreach (var name in path.Skip(1))
                {
                    if (value.Type.Record == null) throw Error("Expected native field");
                    value = FieldOf(node, value, name);
                }
                if (value is NativeMember { Field.Width: > 0 }) throw Error("Bitfields have no addressable storage");
                if (value is not Place place || !(place.Type.Tag is >= Kind.Char and <= Kind.Nuint || place.Type.PointerLike()))
                    throw Error("Expected integer or pointer storage");
                if (effect != X64.Effect.Read && place is Load slot) Invalidate(slot.Slot);
                if (!offsets.TryGetValue(word, out int n))
                {
                    offsets.Add(word, n = cells.Count);
                    cells.Add(place);
                }
                return ("($" + n + ")", place.Type.Size() * 8, true);
            }

            // One LLVM register per distinct address. Keep one spare general
            // register after excluding RSP, RBP and all explicit/implicit families.
            void CheckPressure()
            {
                if (cells.Count != 0 && cells.Count + clobbers.Count - 2 > 13)
                    throw Error("Too many simultaneous register and storage bindings");
            }

            for (number = 1; number < lines.Length - 1; number++)
            {
                var line = lines[number].Split(';')[0].Trim();
                if (line == "") continue;
                if (line.EndsWith(':'))
                {
                    var label = line[..^1];
                    if (!Regex.IsMatch(label, "^" + id + "$") || !labels.Add(label)) throw Error("Invalid or duplicate label");
                    code.Add(Label(label) + ":");
                    continue;
                }
                var tokens = new Regex(@"\s+").Split(line, 2); // split mnemonic from operands
                string op = X64.Canonical(tokens[0].ToLowerInvariant());
                string[] args = tokens.Length == 1 ? [] : tokens[1].Split(',', StringSplitOptions.TrimEntries);
                void Count(int count)
                {
                    if (args.Length != count || args.Contains("")) throw Error($"Expected {count} operands");
                }
                if (index.target.Hosted && op is "in" or "out" or "cli" or "sti" or "hlt")
                    throw Error("Privileged instruction requires uefi-x64 or freestanding-x64");
                if (op == "enterkernel")
                {
                    Count(3);
                    if (!index.target.Firmware || lines.Length != 3)
                        throw Error("ENTERKERNEL requires a dedicated UEFI block");
                    foreach (var word in args)
                    {
                        var operand = Operand(word, X64.Effect.Read);
                        if (!operand.Memory || operand.Bits != 64) throw Error("Expected 64-bit entry, boot and stack variables");
                    }
                    if (cells.Count != 3) throw Error("Expected distinct kernel transfer operands");
                    // Materialize all inputs before switching stacks. CALL pushes
                    // the return address, giving SysV entry RSP mod 16 == 8.
                    clobbers.UnionWith(["rax", "rdi", "rdx"]);
                    code.AddRange(["cli", "cld", "movq ($0), %rax", "movq ($1), %rdi",
                        "movq ($2), %rdx", "andq $$-16, %rdx", "movq %rdx, %rsp",
                        "callq *%rax", "1:", "cli", "hlt", "jmp 1b"]);
                    continue;
                }
                if (op == "mov" && args.Length == 2 && args[1].ToLowerInvariant() is "cr3" or "cr4")
                {
                    if (!index.target.Firmware || !args[0].Equals("rax", StringComparison.OrdinalIgnoreCase))
                        throw Error("Privileged paging inspection requires UEFI and RAX");
                    clobbers.Add("rax");
                    code.Add("movq %" + args[1].ToLowerInvariant() + ", %rax");
                    continue;
                }
                if (X64.Branches.Contains(op))
                {
                    Count(1);
                    jumps[args[0]] = number;
                    code.Add(op + " " + Label(args[0]));
                    continue;
                }
                if (op is "nop" or "cli" or "sti" or "hlt" or "pause" or "lfence" or "sfence" or "mfence" or "cpuid" or "rdtsc")
                {
                    Count(0);
                    if (op == "cpuid") clobbers.UnionWith(["rax", "rbx", "rcx", "rdx"]);
                    if (op == "rdtsc") clobbers.UnionWith(["rax", "rdx"]);
                    CheckPressure();
                    code.Add(op);
                    continue;
                }
                if (op is "in" or "out")
                {
                    Count(2);
                    string acc = args[op == "in" ? 0 : 1].ToLowerInvariant();
                    string port = args[op == "in" ? 1 : 0].ToLowerInvariant();
                    if (acc is not ("al" or "ax" or "eax")) throw Error("Expected AL, AX or EAX");
                    clobbers.Add("rax");
                    if (port == "dx") { clobbers.Add("rdx"); port = "%dx"; }
                    else if (byte.TryParse(port, out byte p)) port = "$$" + p;
                    else throw Error("Expected DX or an 8-bit port");
                    CheckPressure();
                    code.Add(op + (acc == "al" ? "b " : acc == "ax" ? "w " : "l ") +
                        (op == "in" ? $"{port}, %{acc}" : $"%{acc}, {port}"));
                    continue;
                }
                bool unary = op is "inc" or "dec" or "not";
                if (!unary && op is not ("mov" or "add" or "sub" or "and" or "or" or "xor" or "shl" or "shr" or "cmp" or "test"))
                    throw Error("Unsupported instruction");
                Count(unary ? 1 : 2);
                var dest = Operand(args[0], X64.Destination(op));
                var bits = dest.Bits;
                var suffix = bits switch { 8 => "b", 16 => "w", 32 => "l", _ => "q" };
                string source = "";
                if (!unary)
                {
                    bool shift = op is "shl" or "shr";
                    if (BigInteger.TryParse(args[1], out var imm))
                    {
                        bool signed32 = bits == 64 && (dest.Memory || op != "mov");
                        if (shift ? imm < 0 || imm >= bits : signed32 ? imm < int.MinValue || imm > int.MaxValue :
                            imm < -(BigInteger.One << (bits - 1)) || imm >= (BigInteger.One << bits))
                            throw Error("Immediate out of range");
                        source = "$$" + imm;
                    }
                    else
                    {
                        var src = Operand(args[1], X64.Effect.Read);
                        if (shift ? src.Text != "%cl" : src.Bits != bits) throw Error("Operand width mismatch or invalid shift count");
                        if (src.Memory && (dest.Memory || op == "test")) throw Error("Use an intermediate register");
                        if (bits == 8 && (src.Text is "%ah" or "%bh" or "%ch" or "%dh" ||
                            dest.Text is "%ah" or "%bh" or "%ch" or "%dh") &&
                            (src.Memory || dest.Memory || src.Text.Length > 3 || dest.Text.Length > 3))
                            throw Error("High byte register incompatible with REX encoding");
                        source = src.Text;
                    }
                }
                CheckPressure();
                code.Add(op + suffix + " " + (unary ? "" : source + ", ") + dest.Text);
            }
            foreach (var (label, at) in jumps)
                if (!labels.Contains(label)) { number = at; throw Error("Unknown local label"); }
            if (code.Count == labels.Count) { number = 0; throw Error("Empty block"); }
            return new(string.Join(@"\0A", code), cells, clobbers);
        }
    }
}

sealed partial class LLVM
{
    void EmitHardware(HardwareBlock block)
    {
        int depth = held.Count;
        var addresses = block.Cells.Select(Locate).ToArray();
        var constraints = Enumerable.Repeat("r", addresses.Length).Concat(block.Clobbers.Select(c => "~{" + c + "}"));
        var args = addresses.Select(a => "ptr " + a.Address);
        Line($"call void asm sideeffect \"{block.Text}\", \"{string.Join(",", constraints)}\"({string.Join(", ", args)})");
        foreach (var a in addresses.Reverse()) a.Done();
        Forget(depth);
    }
}
