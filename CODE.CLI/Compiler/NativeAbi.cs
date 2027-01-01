namespace CODE.Compiler;

sealed partial class LLVM
{
    // SysV requires callers to extend narrow fixed parameters and callees
    // to extend their result. Win64 ignores the unused register bits.
    string Extension(CodeType type) => target.Abi != NativeAbi.SystemV ? "" : type.Tag switch
    {
        Kind.Bool or Kind.Byte or Kind.Char or Kind.Ushort => "zeroext ",
        Kind.Sbyte or Kind.Short => "signext ",
        _ => ""
    };
    string AbiParameter(CodeType type) => (TypeOf(type) + " " + Extension(type)).TrimEnd();
    string AbiResult(CodeType type) => Extension(type) + TypeOf(type);

    // AAPCS64 passes homogeneous floating aggregates in SIMD registers.
    // A union contributes its largest alternative, not their sum.
    static (Kind Kind,int Count) Homogeneous(CodeType t)
    {
        if (t.Tag is Kind.Float or Kind.Double) return (t.Tag,1);
        if (t.Tag == Kind.Inline)
        {
            var item = Homogeneous(t.Element!.Element);
            return (item.Kind,item.Count * t.Length);
        }
        if (t.Record is not { } record) return default;
        Kind kind = Kind.Void;
        int count = 0;
        foreach (var field in record.Fields.Values)
        {
            var child = Homogeneous(field.Type);
            if (child.Count == 0 || count != 0 && child.Kind != kind) return default;
            kind = child.Kind;
            count = record.Union ? Math.Max(count,child.Count) : count + child.Count;
        }
        return count * (kind == Kind.Float ? 4 : 8) == t.Size() ? (kind,count) : default;
    }

    // Convert a native aggregate to its target register classes. An empty
    // list means memory (hidden result pointer or caller-owned argument).
    string[] RegisterParts(CodeType type)
    {
        int size = type.Size();
        if (target.Microsoft) return size is 1 or 2 or 4 or 8 ? ["i" + size * 8] : [];
        if (target.Arm)
        {
            var h = Homogeneous(type);
            if (h.Count is > 0 and <= 4) return [$"[{h.Count} x {TypeOf(h.Kind)}]"];
            if (size > 16) return [];
            return size <= 8 ? ["i" + size * 8] : ["[2 x i64]"];
        }
        if (size > 16) return [];
        var integer = new bool[(size + 7) / 8];
        bool Visit(CodeType item, int offset)
        {
            if (offset % item.Align() != 0) return false;
            if (item.Record is { } nested)
            {
                foreach (var field in nested.Fields.Values)
                {
                    if (field.Width == 0)
                    {
                        if (!Visit(field.Type,offset + field.Offset)) return false;
                        continue;
                    }
                    int start = offset + field.Offset;
                    for (int i=start / 8;i<=(start + (field.Shift + field.Width - 1) / 8) / 8;i++) integer[i] = true;
                }
                return true;
            }
            if (item.Tag == Kind.Inline)
            {
                var element = item.Element!.Element;
                return Enumerable.Range(0, item.Length).All(i => Visit(element, offset + i * element.Size()));
            }
            if (item.Tag is not (Kind.Float or Kind.Double)) integer[offset / 8] = true;
            return true;
        }
        if (!Visit(type, 0)) return [];
        return integer.Select((isInteger, i) =>
        {
            int width = Math.Min(8, size - 8 * i);
            return isInteger ? "i" + width * 8 : width == 4 ? "float" : "double";
        }).ToArray();
    }

    // The tail of a 9..15 byte composite occupies a full second register.
    string AggregateStorage(CodeType type)
    {
        if (!target.Arm || type.Size() is <= 8 or >= 16) return Temp($"alloca {TypeOf(type)}, align 16");
        var buffer = Temp("alloca i128, align 16");
        Line($"store i128 0, ptr {buffer}");
        return buffer;
    }

    static bool AggregateImport(Function f) => f.Import != null &&
        (f.Result.Record != null || f.Parameters.Any(p => p.Type.Record != null));

    // A separate frame keeps all temporary copies out of application loops.
    void ImportAggregate(Function f, string library, string export)
    {
        var signature = new List<string>();
        var args = new List<string>();
        int gp = 0, sse = 0;
        void Argument(string type, string value)
        {
            signature.Add(type);
            args.Add(type + " " + value);
        }
        var result = TypeOf(f.Result);
        var parameters = f.Parameters.Select((p, i) => $"{TypeOf(p.Type)} %a{i}");
        code.AppendLine($"define internal {result} @{Name(f)}({string.Join(", ", parameters)}) {{");
        string? storage = null;
        string[] parts = [];
        var returned = AbiResult(f.Result);
        if (f.Result.Record != null)
        {
            storage = AggregateStorage(f.Result);
            parts = RegisterParts(f.Result);
            if (parts.Length == 0)
            {
                Argument($"ptr sret({result}) align {f.Result.Align()}", storage);
                gp++;
                returned = "void";
            }
            else returned = parts.Length == 1 ? parts[0] : "{" + string.Join(", ", parts) + "}";
        }
        string Cell(string start, int part) => part == 0 ? start : Temp($"getelementptr i8, ptr {start}, i64 8");
        for (int i = 0; i < f.Parameters.Length; i++)
        {
            var type = f.Parameters[i].Type;
            var ir = TypeOf(type);
            if (type.Record == null)
            {
                if (type.Tag is Kind.Float or Kind.Double) sse++; else gp++;
                Argument(AbiParameter(type), "%a" + i);
                continue;
            }
            var local = AggregateStorage(type);
            Line($"store {ir} %a{i}, ptr {local}");
            var pieces = RegisterParts(type);
            int ints = pieces.Count(p => p.StartsWith('i'));
            int floats = pieces.Length - ints;
            if (pieces.Length == 0 || target.Abi == NativeAbi.SystemV && (gp + ints > 6 || sse + floats > 8))
            {
                Argument(target.Abi != NativeAbi.SystemV ? "ptr" : $"ptr byval({ir}) align 8", local);
                continue;
            }
            gp += ints; sse += floats;
            for (int j = 0; j < pieces.Length; j++)
                Argument(pieces[j], Temp($"load {pieces[j]}, ptr {Cell(local, j)}, align 1"));
        }
        Register(library, export, $"{returned} @{export}({string.Join(", ", signature)})");
        var call = $"call {returned} @{export}({string.Join(", ", args)})";
        string value = "";
        if (returned == "void") Line(call); else value = Temp(call);
        if (storage != null)
        {
            for (int i = 0; i < parts.Length; i++)
            {
                var item = parts.Length == 1 ? value : Temp($"extractvalue {returned} {value}, {i}");
                Line($"store {parts[i]} {item}, ptr {Cell(storage, i)}, align 1");
            }
            value = Temp($"load {result}, ptr {storage}");
        }
        Line($"ret {result} {value}");
        code.AppendLine("}");
    }
}
