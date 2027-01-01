using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using static CODE.Compiler.NativeTools;

namespace CODE.Compiler;

// Read ECMA-335 tables without loading or executing an assembly. Only
// native imports and explicitly requested Win32 declarations are emitted.
internal sealed class Win32Bindings(MetadataReader reader) : ISignatureTypeProvider<string,object?>
{
    readonly Dictionary<string,string> lines = [];
    readonly HashSet<TypeDefinitionHandle> visited = [];
    readonly HashSet<TypeReferenceHandle> resolving = [];

    TypeDefinitionHandle Resolve(TypeReferenceHandle h)
    {
        if (!resolving.Add(h)) throw Unsupported("circular metadata reference");
        var type = reader.GetTypeReference(h);
        var scope = type.ResolutionScope;
        var candidates = scope.Kind switch
        {
            HandleKind.TypeReference => reader.GetTypeDefinition(Resolve((TypeReferenceHandle)scope)).GetNestedTypes().AsEnumerable(),
            HandleKind.ModuleDefinition => reader.TypeDefinitions.Where(d => !reader.GetTypeDefinition(d).IsNested),
            _ => throw Unsupported("external type " + Text(type.Name))
        };
        var matches = candidates.Where(h =>
        {
            var def = reader.GetTypeDefinition(h);
            return Text(def.Name) == Text(type.Name) && Text(def.Namespace) == Text(type.Namespace);
        }).Take(2).ToArray();
        resolving.Remove(h);
        if (matches.Length != 1) throw Unsupported("unresolved or ambiguous type " + Text(type.Name));
        return matches[0];
    }
    static InvalidDataException Unsupported(string detail) => new("Unsupported Win32 metadata: " + detail);
    string Text(StringHandle handle) => reader.GetString(handle);
    const string GuidRecord = "native struct GUID { uint data1; ushort data2; ushort data3; byte data4[8]; }";

    internal static string Generate(string file,string ns,HashSet<string> filters,string? library)
    {
        using var input = File.OpenRead(file);
        using var pe = new PEReader(input);
        var r = pe.GetMetadataReader(MetadataReaderOptions.None);
        if (filters.Count == 0) throw new ArgumentException("Select Win32 metadata declarations with --symbol Name (repeatable)");
        var bindings = new Win32Bindings(r);
        foreach (var handle in r.TypeDefinitions)
        {
            var type = r.GetTypeDefinition(handle);
            string name = r.GetString(type.Name);
            if (r.GetString(type.Namespace).StartsWith("Windows.Win32.") == false) continue;
            if (filters.Contains(name)) bindings.Define(handle);
            if (name != "Apis") continue;
            foreach (var method in type.GetMethods())
            {
                var m = r.GetMethodDefinition(method);
                string id = r.GetString(m.Name);
                if (!filters.Contains(id)) continue;
                if ((m.Attributes & MethodAttributes.PinvokeImpl) == 0) throw Unsupported(id + " is not a native import");
                var import = m.GetImport();
                string dll = r.GetString(r.GetModuleReference(import.Module).Name);
                if (library != null && !dll.Equals(library,StringComparison.OrdinalIgnoreCase))
                    throw Unsupported(id + " belongs to " + dll);
                var entry = r.GetString(import.Name);
                var sig = m.DecodeSignature(bindings,null);
                if (sig.Header.CallingConvention == SignatureCallingConvention.VarArgs) throw Unsupported("varargs " + id);
                var args = sig.ParameterTypes.Select((t,i) => $"{t} p{i}");
                bindings.lines.Add(id,$"extern \"{dll}\" win64 \"{entry}\" {sig.ReturnType} {Name(id)}({string.Join(", ",args)});");
            }
            foreach (var field in type.GetFields())
            {
                var f = r.GetFieldDefinition(field);
                string id = r.GetString(f.Name);
                if (filters.Contains(id)) bindings.lines.Add(id,$"def {Name(id)} as {bindings.Constant(f)};");
            }
        }
        foreach (var item in filters)
            if (!bindings.lines.ContainsKey(item)) throw new InvalidDataException("Missing Win32 metadata declaration " + item);
        return $"namespace {ns} {{\n    " + string.Join("\n    ",bindings.lines.Values) + "\n}\n";
    }

    string Constant(FieldDefinition field)
    {
        if (field.GetDefaultValue().IsNil) throw Unsupported("nonliteral " + Text(field.Name));
        var c = reader.GetConstant(field.GetDefaultValue());
        var data = reader.GetBlobReader(c.Value);
        return c.TypeCode switch
        {
            ConstantTypeCode.Int32 => data.ReadInt32().ToString(),
            ConstantTypeCode.UInt32 => data.ReadUInt32() + "u",
            ConstantTypeCode.Int64 => data.ReadInt64() + "L",
            ConstantTypeCode.UInt64 => data.ReadUInt64() + "UL",
            ConstantTypeCode.Byte => data.ReadByte().ToString(),
            ConstantTypeCode.Int16 => data.ReadInt16().ToString(),
            ConstantTypeCode.UInt16 => data.ReadUInt16().ToString(),
            _ => throw Unsupported("constant type " + c.TypeCode)
        };
    }

    string Define(TypeDefinitionHandle handle)
    {
        var t = reader.GetTypeDefinition(handle);
        string rawName = Text(t.Name);
        string name = Name(rawName);
        if (!visited.Add(handle)) return name;
        var fields = t.GetFields().Select(reader.GetFieldDefinition).ToArray();
        string basis = t.BaseType.Kind == HandleKind.TypeReference ? Text(reader.GetTypeReference((TypeReferenceHandle)t.BaseType).Name) : "";
        if (basis == "Enum")
        {
            var underlying = fields.Single(f => Text(f.Name) == "value__").DecodeSignature(this,null);
            if (underlying is not ("int" or "uint")) throw Unsupported("enum width " + name);
            var items = fields.Where(f => !f.GetDefaultValue().IsNil).Select(f =>
                Name(Text(f.Name)) + " = " + int.Parse(Constant(f).TrimEnd('u')));
            lines.Add(rawName,$"enum {name} {{ {string.Join(", ",items)} }}");
        }
        else if (t.Attributes.HasFlag(TypeAttributes.Interface))
        {
            var slots = new List<string>();
            var parents = new HashSet<TypeDefinitionHandle>();
            void Append(TypeDefinition iface)
            {
                var bases = iface.GetInterfaceImplementations().ToArray();
                if (bases.Length > 1) throw Unsupported("multiple COM bases");
                if (bases.Length == 1)
                {
                    var parent = reader.GetInterfaceImplementation(bases[0]).Interface;
                    var parentHandle = parent.Kind == HandleKind.TypeReference ? Resolve((TypeReferenceHandle)parent) : (TypeDefinitionHandle)parent;
                    if (!parents.Add(parentHandle)) throw Unsupported("circular COM hierarchy");
                    Append(reader.GetTypeDefinition(parentHandle));
                }
                foreach (var method in iface.GetMethods())
                {
                    var m = reader.GetMethodDefinition(method);
                    var signature = m.DecodeSignature(this,null);
                    string args = string.Join(", ",signature.ParameterTypes.Prepend("Pointer"));
                    slots.Add($"native win64 ({args}) -> {signature.ReturnType} {Name(Text(m.Name))};");
                }
            }
            Append(t);
            lines.Add(rawName,$"native struct {name}Table {{ {string.Join(" ",slots)} }}\n    native struct {name} {{ Pointer<{name}Table> table; }}");
        }
        else if (basis == "ValueType")
        {
            var members = fields.Where(f => !f.Attributes.HasFlag(FieldAttributes.Static)).ToArray();
            if (members.Length == 0) throw Unsupported("empty record " + name);
            var layout = t.GetLayout();
            if (layout.Size > 0) throw Unsupported("explicit size " + name);
            var types = members.Select(f => f.DecodeSignature(this,null)).ToArray();
            if (members.Length == 1 && (Text(members[0].Name) == "Value" || Text(members[0].Name) == "value"))
                lines.Add(rawName,$"def {name} as {types[0]};");
            else
            {
                bool union = t.Attributes.HasFlag(TypeAttributes.ExplicitLayout);
                if (union && members.Any(f => f.GetOffset() != 0)) throw Unsupported("explicit offsets " + name);
                var parts = members.Select((f,i) => $"{types[i]} {Name(Text(f.Name))};");
                string pack = layout.PackingSize == 0 ? "" : $"({layout.PackingSize})";
                lines.Add(rawName,$"native{pack} {(union ? "union" : "struct")} {name} {{ {string.Join(" ",parts)} }}");
            }
        }
        else throw Unsupported("non-native type " + rawName);
        return name;
    }

    public string GetTypeFromDefinition(MetadataReader r,TypeDefinitionHandle h,byte kind) => Define(h);
    public string GetTypeFromReference(MetadataReader r,TypeReferenceHandle h,byte kind)
    {
        var t = r.GetTypeReference(h);
        string name = Text(t.Name);
        if (name == "Guid" && Text(t.Namespace) == "System") { lines.TryAdd("GUID",GuidRecord); return "GUID"; }
        return Define(Resolve(h));
    }
    public string GetPrimitiveType(PrimitiveTypeCode code) => code switch
    {
        PrimitiveTypeCode.Void => "void", PrimitiveTypeCode.Int32 => "int", PrimitiveTypeCode.UInt32 => "uint",
        PrimitiveTypeCode.Byte => "byte", PrimitiveTypeCode.SByte => "sbyte", PrimitiveTypeCode.Char => "ushort",
        PrimitiveTypeCode.Int16 => "short", PrimitiveTypeCode.UInt16 => "ushort", PrimitiveTypeCode.Single => "float",
        PrimitiveTypeCode.Double => "double", PrimitiveTypeCode.Int64 => "long", PrimitiveTypeCode.UInt64 => "ulong",
        PrimitiveTypeCode.IntPtr => "nint", PrimitiveTypeCode.UIntPtr => "nuint", _ => throw Unsupported(code.ToString())
    };
    public string GetPointerType(string type) => type == "void" ? "Pointer" : $"Pointer<{type}>";
    public string GetByReferenceType(string type) => throw Unsupported("managed reference");
    public string GetArrayType(string t,ArrayShape s) => throw Unsupported("array");
    public string GetSZArrayType(string t) => throw Unsupported("array");
    public string GetFunctionPointerType(MethodSignature<string> s) => throw Unsupported("function pointer");
    public string GetGenericInstantiation(string t,ImmutableArray<string> a) => throw Unsupported("generic");
    public string GetGenericMethodParameter(object? c,int i) => throw Unsupported("generic");
    public string GetGenericTypeParameter(object? c,int i) => throw Unsupported("generic");
    public string GetModifiedType(string m,string t,bool r) => throw Unsupported("modified type");
    public string GetPinnedType(string t) => throw Unsupported("pinned");
    public string GetTypeFromSpecification(MetadataReader r,object? c,TypeSpecificationHandle h,byte b) => throw Unsupported("type specification");
}
