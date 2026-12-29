namespace CODE.Compiler;

sealed partial class LLVM
{
    // SysV requires callers to extend narrow fixed parameters and callees
    // to extend their result. Win64 ignores the unused register bits.
    string Extension(CodeType type) => target.Microsoft ? "" : type.Tag switch
    {
        Kind.Bool or Kind.Byte or Kind.Char or Kind.Ushort => "zeroext ",
        Kind.Sbyte or Kind.Short => "signext ",
        _ => ""
    };
    string AbiParameter(CodeType type) => (TypeOf(type) + " " + Extension(type)).TrimEnd();
    string AbiResult(CodeType type) => Extension(type) + TypeOf(type);

    // Convert a native aggregate to its x64 register classes. An empty
    // list means memory (hidden result pointer or caller-owned argument).
    string[] RegisterParts(CodeType type)
    {
        int size = type.Size();
        if (target.Microsoft) return size is 1 or 2 or 4 or 8 ? ["i" + size * 8] : [];
        if (size > 16) return [];
        var integer = new bool[(size + 7) / 8];
        bool Visit(CodeType item, int offset)
        {
            if (offset % item.Align() != 0) return false;
            if (item.Record is { } nested) return nested.Fields.Values.All(f => Visit(f.Type, offset + f.Offset));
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
            storage = Temp($"alloca {result}, align 16");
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
            var local = Temp($"alloca {ir}, align 16");
            Line($"store {ir} %a{i}, ptr {local}");
            var pieces = RegisterParts(type);
            int ints = pieces.Count(p => p.StartsWith('i'));
            int floats = pieces.Length - ints;
            if (pieces.Length == 0 || !target.Microsoft && (gp + ints > 6 || sse + floats > 8))
            {
                Argument(target.Microsoft ? "ptr" : $"ptr byval({ir}) align 8", local);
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
