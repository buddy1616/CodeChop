using System.Text;

namespace CODE.Compiler;

sealed partial class LLVM
{
    // Reverse the import ABI lowering. Keep CODE calls on their existing
    // convention, including their borrowed receiver and owned return value.
    void ExportWrapper(Function f, string name, bool native, bool localBridge = false)
    {
        var parameters = new List<string>();
        var arguments = new List<string>();
        string Param(string type)
        {
            var id = "%in" + parameters.Count;
            parameters.Add(type + " " + id);
            return id;
        }
        var result = TypeOf(f.Result);
        var returned = native ? AbiResult(f.Result) : result;
        string[] parts = [];
        string? destination = null;
        int gp = 0, fp = 0;
        if (native && f.Result.Record != null)
        {
            parts = RegisterParts(f.Result);
            if (parts.Length == 0)
            {
                destination = Param($"ptr sret({result}) align {f.Result.Align()}");
                gp++;
                returned = "void";
            }
            else returned = parts.Length == 1 ? parts[0] : "{" + string.Join(", ",parts) + "}";
        }
        int start = code.Length;
        string? previous = null;
        if (CrossModule)
        {
            previous = Temp("call ptr @code.state()");
            var context = native ? Temp("alloca [2 x ptr], align 8") : Param("ptr");
            if (native) Line($"store [2 x ptr] zeroinitializer, ptr {context}");
            Line($"call void @code.bind(ptr {context})");
        }
        if (f.Owner != null) arguments.Add("ptr " + Param("ptr"));
        foreach (var p in f.Parameters)
        {
            var t = p.Type;
            var ir = TypeOf(t);
            if (!native || t.Record == null)
            {
                if (t.Tag is Kind.Float or Kind.Double) fp++; else gp++;
                arguments.Add(ir + " " + Param(native ? AbiParameter(t) : ir));
                continue;
            }
            var pieces = RegisterParts(t);
            int ints = pieces.Count(s => s.StartsWith('i'));
            int floats = pieces.Length - ints;
            string local;
            if (pieces.Length == 0 || target.Abi == NativeAbi.SystemV && (gp + ints > 6 || fp + floats > 8))
                local = Param(target.Abi != NativeAbi.SystemV ? "ptr" : $"ptr byval({ir}) align 8");
            else
            {
                gp += ints;
                fp += floats;
                local = AggregateStorage(t);
                foreach (var piece in pieces.Select((type,i) => (type,i)))
                {
                    var address = Temp($"getelementptr i8, ptr {local}, i64 {piece.i * 8}");
                    Line($"store {piece.type} {Param(piece.type)}, ptr {address}, align 1");
                }
            }
            arguments.Add(ir + " " + Temp($"load {ir}, ptr {local}, align 1"));
        }
        code.Insert(start,$"define {(localBridge ? "internal " : "")}{returned} @{name}({string.Join(", ",parameters)}){(target.Hosted ? "" : " noredzone nounwind")} {{\n");
        var call = $"call {result} @{Name(f)}({string.Join(", ",arguments)})";
        string value = "";
        if (result == "void") Line(call); else value = Temp(call);
        if (native && f.Result.Record != null)
        {
            var buffer = destination ?? AggregateStorage(f.Result);
            Line($"store {result} {value}, ptr {buffer}, align 1");
            value = "poison";
            for (int i = 0; i < parts.Length; i++)
            {
                var address = Temp($"getelementptr i8, ptr {buffer}, i64 {i*8}");
                var part = Temp($"load {parts[i]}, ptr {address}, align 1");
                value = parts.Length == 1 ? part : Temp($"insertvalue {returned} {value}, {parts[i]} {part}, {i}");
            }
        }
        if (native) Unhandled();
        if (previous != null) Line($"call void @code.bind(ptr {previous})");
        Line(returned == "void" ? "ret void" : $"ret {(parts.Length > 0 ? returned : result)} {value}");
        code.AppendLine("}");
    }
}

static class NativeHeader
{
    internal static string Generate(Dictionary<string,Function> exports)
    {
        var header = new StringBuilder("#pragma once\n#include <stdint.h>\n#include <stdbool.h>\n#ifdef __cplusplus\nextern \"C\" {\n#endif\n");
        var seen = new HashSet<string>();
        string Args(Function f) => f.Parameters.Length == 0 ? "void" : string.Join(", ",f.Parameters.Select(p => Type(p.Type)));
        string Type(CodeType t)
        {
            if (t.Record is { } record)
            {
                var name = record.Name.Replace('.','_');
                if (seen.Add(name))
                {
                    var keyword = record.Union ? "union" : "struct";
                    header.AppendLine($"typedef {keyword} {name} {name};");
                    var fields = new StringBuilder();
                    foreach (var (field,item) in record.Fields)
                    {
                        var inline = item.Type.Tag == Kind.Inline;
                        var type = Type(inline ? item.Type.Element!.Element : item.Type);
                        var suffix = inline ? $"[{item.Type.Length}]" : item.Width == 0 ? "" : $" : {item.Width}";
                        fields.AppendLine($"    {type} {field}{suffix};");
                    }
                    var pack = record.Syntax.NUMBER()?.GetText();
                    if (pack != null) header.AppendLine($"#pragma pack(push, {pack})");
                    header.AppendLine($"{keyword} {name} {{\n{fields}}};");
                    if (pack != null) header.AppendLine("#pragma pack(pop)");
                }
                return name;
            }
            if (t.Signature is { } signature)
            {
                string name = "callback_" + Modules.Hash(signature.Name)[..16];
                if (seen.Add(name)) header.AppendLine((string)$"typedef {Type(signature.Contract.Result)} (*{name})({Args(signature.Contract)});");
                return name;
            }
            return t.Tag switch
            {
                Kind.Pointer => Type(t.Element!.Element) + "*", Kind.Ptr => "void*",
                Kind.Bool => "bool", Kind.Sbyte => "int8_t", Kind.Char or Kind.Byte => "uint8_t",
                Kind.Short => "int16_t", Kind.Ushort => "uint16_t", Kind.Int or Kind.Enum => "int32_t",
                Kind.Uint => "uint32_t", Kind.Long => "int64_t", Kind.Ulong => "uint64_t",
                Kind.Nint => "intptr_t", Kind.Nuint => "uintptr_t", Kind.Float => "float",
                Kind.Double => "double", Kind.Void => "void",
                _ => throw new InvalidDataException("Unsupported header type " + t)
            };
        }
        foreach (var (name,f) in exports) header.AppendLine((string)$"{Type(f.Result)} {name}({Args(f)});");
        return header.AppendLine("#ifdef __cplusplus\n}\n#endif").ToString();
    }
}
