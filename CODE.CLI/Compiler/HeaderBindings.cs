using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using static CODE.Compiler.Clang;
using static CODE.Compiler.NativeTools;

namespace CODE.Compiler;

internal sealed class HeaderBindings(string ns, NativeTarget target)
{
    record Layout(string Name,long Size,long Alignment,List<(string Name,long Bit)> Fields);
    readonly List<Layout> layouts = [];
    readonly Dictionary<nint,string> aliases = [];
    static string Label(Cursor c) => Clang.String(clang_getCursorSpelling(c));
    static string Spell(CType t) => Clang.String(clang_getTypeSpelling(t));
    string Tag(Cursor c) => aliases.TryGetValue(c.A,out var id) ? id : Name(Label(c));

    internal void Validate(Compilation compilation)
    {
        foreach (var layout in layouts)
        {
            var actual = compilation.BindingLayout(ns + "." + layout.Name);
            if (actual.Size != layout.Size || actual.Alignment != layout.Alignment ||
                layout.Fields.Any(item => !actual.Fields.TryGetValue(item.Name,out var f) || f.Offset*8L + f.Shift != item.Bit))
                throw new InvalidDataException("CODE layout differs from Clang for " + layout.Name);
        }
    }

    string TypeName(CType raw)
    {
        var type = clang_getCanonicalType(raw);
        switch (type.Kind)
        {
            case 2: return "void";
            case 3: return "bool";
            case >= 4 and <= 20:
                bool unsigned = type.Kind <= 12 || type.Kind == 15 && target.Windows;
                return (unsigned,clang_Type_getSizeOf(type)) switch
                {
                    (true,1) => "byte", (false,1) => "sbyte", (true,2) => "ushort", (false,2) => "short",
                    (true,4) => "uint", (false,4) => "int", (true,8) => "ulong", (false,8) => "long",
                    _ => throw new InvalidDataException("Unsupported C integer " + Spell(type))
                };
            case 21: return "float";
            case 22: return "double";
            case 101:
                var item = clang_getCanonicalType(clang_getPointeeType(type));
                if (item.Kind == 2) return "Pointer";
                if (item.Kind == 111)
                {
                    if (clang_isFunctionTypeVariadic(item) != 0) throw new InvalidDataException("Variadic callbacks are unsupported");
                    return "native " + Signature(item,"");
                }
                return "Pointer<" + TypeName(item) + ">";
            case 105 or 106: return Tag(clang_getTypeDeclaration(type));
            default: throw new InvalidDataException("Unsupported C type " + Spell(type));
        }
    }

    string Signature(CType type,string symbol)
    {
        var convention = clang_getFunctionTypeCallingConv(type) switch
        {
            1 => "cdecl", 2 when target.Windows => "stdcall", 10 when target.Windows => "win64",
            _ => throw new InvalidDataException("Unsupported calling convention " + Spell(type))
        };
        int count = clang_getNumArgTypes(type);
        if (count < 0) throw new InvalidDataException("Expected C prototype " + symbol);
        bool callback = symbol.Length == 0;
        var parameters = Enumerable.Range(0,count).Select(i => TypeName(clang_getArgType(type,(uint)i)) + (callback ? "" : " p" + i)).ToList();
        if (clang_isFunctionTypeVariadic(type) != 0) parameters.Add("...");
        var list = "(" + string.Join(", ",parameters) + ")";
        var result = TypeName(clang_getResultType(type));
        return callback ? $"{convention} {list} -> {result}" : $"{convention} \"{symbol}\" {result} {Name(symbol)}{list}";
    }

    string Record(Cursor c,CType type)
    {
        var name = Tag(c);
        var fields = new List<(string,long)>();
        var text = new StringBuilder();
        foreach (var f in Children(c))
        {
            if (f.Kind is 2 or 3) throw new InvalidDataException("Use separately named nested C records in " + name);
            if (f.Kind != 6) continue;
            var field = Name(Label(f));
            var item = clang_getCanonicalType(clang_getCursorType(f));
            string tail = "";
            if (item.Kind == 112)
            {
                tail = "[" + clang_getArraySize(item) + "]";
                item = clang_getArrayElementType(item);
            }
            if (clang_Cursor_isBitField(f) != 0) tail = " : " + clang_getFieldDeclBitWidth(f);
            text.AppendLine($"        {TypeName(item)} {field}{tail};");
            fields.Add((field,clang_Cursor_getOffsetOfField(f)));
        }
        var alignment = clang_Type_getAlignOf(type);
        layouts.Add(new(name,clang_Type_getSizeOf(type),alignment,fields));
        bool packed = Children(c).Any(f => f.Kind == 6 && clang_Type_getAlignOf(clang_getCursorType(f)) > alignment);
        string pack = packed ? $"({alignment})" : "";
        return $"native{pack} {(c.Kind == 2 ? "struct" : "union")} {name} {{\n{text}    }}";
    }

    static string? Macro(nint unit,Cursor c)
    {
        clang_tokenize(unit,clang_getCursorExtent(c),out var ptr,out var count);
        try
        {
            if (count == 1) return null;
            if (count == 2)
            {
                var token = Marshal.PtrToStructure<Token>(ptr + Marshal.SizeOf<Token>());
                var text = Clang.String(clang_getTokenSpelling(unit,token));
                if (Regex.IsMatch(text,@"^(0|[1-9][0-9]*)[uU]?[lL]?$")) return $"def {Name(Label(c))} as {text};";
                if (Regex.IsMatch(text,@"^0[xX][0-9a-fA-F]+[uU]?$"))
                {
                    ulong number = Convert.ToUInt64(text.TrimEnd('U','u'),16);
                    return $"def {Name(Label(c))} as {number}{(number > int.MaxValue || text.EndsWith('u') || text.EndsWith('U') ? "u" : "")};";
                }
            }
            Console.Error.WriteLine("Unsupported macro skipped: " + Label(c));
            return null;
        }
        finally { clang_disposeTokens(unit,ptr,count); }
    }

    internal string Generate(string file,string library,List<string> flags)
    {
        string[] args = ["-x","c","-std=c17","--target="+target.Triple,..flags];
        var index = clang_createIndex(0,0);
        nint unit = 0;
        try
        {
            unit = clang_parseTranslationUnit(index,file,args,args.Length,0,0,1);
            if (unit == 0) throw new InvalidDataException("Clang could not parse " + file);
            for (uint i=0;i<clang_getNumDiagnostics(unit);i++)
            {
                var d = clang_getDiagnostic(unit,i);
                try
                {
                    var message = Clang.String(clang_formatDiagnostic(d,3));
                    if (clang_getDiagnosticSeverity(d) >= 3) throw new InvalidDataException(message);
                    Console.Error.WriteLine(message);
                }
                finally { clang_disposeDiagnostic(d); }
            }
            var decls = Children(clang_getTranslationUnitCursor(unit)).Where(c =>
                clang_Location_isFromMainFile(clang_getCursorLocation(c)) != 0 ||
                c.Kind is 2 or 3 or 5 or 20 && clang_Location_isInSystemHeader(clang_getCursorLocation(c)) == 0).ToArray();
            foreach (var alias in decls.Where(c => c.Kind == 20))
            {
                var decl = clang_getTypeDeclaration(clang_getCanonicalType(clang_getTypedefDeclUnderlyingType(alias)));
                if (decl.Kind is 2 or 3 or 5 && (Label(decl) == "" || Label(decl).Contains("unnamed")))
                    aliases.TryAdd(decl.A,Name(Label(alias)));
            }
            var lines = new List<string>();
            foreach (var c in decls)
            {
                string name = Label(c);
                var type = clang_getCursorType(c);
                switch (c.Kind)
                {
                    case 501:
                        if (Macro(unit,c) is { } macro) lines.Add(macro);
                        break;
                    case 2 or 3 when clang_isCursorDefinition(c) != 0:
                        lines.Add(Record(c,type));
                        break;
                    case 5 when clang_isCursorDefinition(c) != 0:
                        if (clang_Type_getSizeOf(clang_getEnumDeclIntegerType(c)) != 4) throw new InvalidDataException("Unsupported enum width " + name);
                        var values = Children(c).Where(f => f.Kind == 7).Select(f => $"{Name(Label(f))} = {checked((int)clang_getEnumConstantDeclValue(f))}");
                        lines.Add($"enum {Tag(c)} {{ {string.Join(", ",values)} }}");
                        break;
                    case 20:
                        var underlying = TypeName(clang_getTypedefDeclUnderlyingType(c));
                        if (Name(name) != underlying) lines.Add($"def {Name(name)} as {underlying};");
                        break;
                    case 8 or 9:
                        if (clang_getCursorLinkage(c) != 4) throw new InvalidDataException("Expected external linkage for " + name);
                        if (Children(c).Any(child => child.Kind == 407)) throw new InvalidDataException("Assembly name overrides unsupported for " + name);
                        var signature = c.Kind == 8 ? Signature(type,name) : $"& \"{name}\" Pointer<{TypeName(type)}> {Name(name)}()";
                        lines.Add($"extern \"{library}\" {signature};");
                        break;
                }
            }
            if (lines.Count == 0) throw new InvalidDataException("No supported header declarations");
            return $"namespace {ns} {{\n    " + string.Join("\n    ",lines.Distinct()) + "\n}\n";
        }
        finally
        {
            if (unit != 0) clang_disposeTranslationUnit(unit);
            clang_disposeIndex(index);
        }
    }
}
