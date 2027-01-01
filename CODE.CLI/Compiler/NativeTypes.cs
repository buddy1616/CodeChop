using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

public sealed class NativeRecord(string name, NativeDeclContext syntax, Location at, string scope)
{
    public string Name => name;
    internal NativeDeclContext Syntax => syntax;
    internal Location At => at;
    internal string Scope => scope;
    public CodeType Type => new(Kind.Record, Record: this);
    internal int Size, Alignment = 1;
    internal int? Pack;
    internal bool Visiting;
    internal bool Union => Syntax.nativeShape().GetText() == "union";
    internal bool Overlay { get; set; }
    internal readonly Dictionary<string, NativeField> Fields = [];
    internal readonly List<CodeType> Parts = [];
}
public record NativeField(CodeType Type, int Offset, int Index, int Shift = 0, int Width = 0);
public sealed record NativeSignature(string Name, string Convention, Function Contract);
public record NativeMember(Value Owner, NativeField Field) : Place(Field.Type);
public record Indirect(Value Address, CodeType Item, bool Volatile = false) : Place(Item);
public record AddressOf(Place Storage, CodeType Pointer) : Value(Pointer);
public record ShiftPointer(Value Base, Value Delta, CodeType Pointer) : Value(Pointer);
public record NativeCast(Value Source, CodeType Destination) : Value(Destination);
public record RecordInit(CodeType RecordType, List<(int Index, Value Value)> Items) : Value(RecordType);
public record NativeCall(Value Target, Value[] Arguments) : Value(Target.Type.Signature!.Contract.Result);
public record RegisterCallback(CodeType SignatureType, Value Managed) : Value(SignatureType);
public record ReleaseCallback(Value Native) : Value(Kind.Void);

static class Abi
{
    public static bool Unsigned(this Kind k) => k is Kind.Byte or Kind.Char or Kind.Ushort or Kind.Uint or Kind.Ulong or Kind.Nuint or Kind.Pointer or Kind.Ptr;
    public static bool PointerLike(this CodeType t) => t.Tag is Kind.Ptr or Kind.Pointer;
    public static int Size(this CodeType t) => t.Tag switch
    {
        Kind.Bool or Kind.Char or Kind.Byte or Kind.Sbyte => 1,
        Kind.Short or Kind.Ushort => 2,
        Kind.Int or Kind.Uint or Kind.Float or Kind.Enum => 4,
        Kind.Record => t.Record!.Size,
        Kind.Inline => checked(t.Element!.Element.Size() * t.Length),
        Kind.Void => 0,
        _ => 8
    };
    public static int Align(this CodeType t) => t.Record?.Alignment ?? (t.Tag == Kind.Inline ? t.Element!.Element.Align() : t.Size());
    public static bool Native(this CodeType t) => !t.Counted && t != Kind.Void;
    public static bool Widens(CodeType from, CodeType to)
    {
        if (to.Tag is Kind.Double or Kind.Float) return from.Tag < to.Tag;
        if (from.Tag >= Kind.Float) return false;
        return from.Size() < to.Size() && (!to.Tag.Unsigned() || from.Tag.Unsigned());
    }
}

public sealed partial class Compilation
{
    readonly Dictionary<string, NativeRecord> records = [];
    readonly Dictionary<string, NativeSignature> nativeFunctions = [];
    static CodeType Pointer(CodeType item, Location at)
    {
        if (!item.Native()) throw Problem(at, "Pointer requires unmanaged storage");
        return new(Kind.Pointer, Element: new(item));
    }
    CodeType NativeFunction(CallbackContext syntax, string convention, string scope, Location at)
    {
        if (syntax.callbackParam().Any(p => p.modifier != null)) throw Problem(at, "Use Pointer<T> for native output parameters");
        var types = syntax.callbackParam().Select(p => ResolveType(p.spec(), scope, at)).Append(ResolveType(syntax.spec(), scope, at)).ToArray();
        if (types[..^1].Any(t => !t.Native() || t.Record != null) || types[^1].Counted || types[^1].Record != null)
            throw Problem(at, "Native function references require scalar ABI types");
        var name = convention + "(" + Key(types[..^1]) + ")->" + types[^1];
        if (!nativeFunctions.TryGetValue(name, out var signature))
        {
            var parameters = types[..^1].Select((t, i) => new Parameter("arg" + i, t)).ToArray();
            nativeFunctions.Add(name, signature = new(name, convention, new Function(name, at, types[^1], parameters, null, null)));
        }
        return new(Kind.NativeFn, Signature: signature);
    }
    void Layout(NativeRecord record)
    {
        if (record.Visiting) throw Problem(record.At, "Recursive native layout " + record.Name);
        if (record.Size != 0) return;
        record.Visiting = true;
        int Dimension(ExprContext expr)
        {
            if (!IntegralConstant(EvaluateConstant(expr,record.Scope,record.At),out long value) ||
                value < 1 || value > int.MaxValue) return 0;
            return (int)value;
        }
        if (record.Syntax.expr() is { } packing) record.Pack = Dimension(packing);
        int pack = record.Pack ?? 8;
        if (pack is not (1 or 2 or 4 or 8))
            throw Problem(record.At, "Native packing must be 1, 2, 4 or 8");
        void Pad(int alignment)
        {
            int extra = (alignment - record.Size % alignment) % alignment;
            if (extra == 0) return;
            record.Parts.Add(new(Kind.Inline, Element: new(Kind.Byte), Length: extra));
            record.Size += extra;
        }
        var fields = record.Syntax.nativeField();
        record.Overlay = record.Union || fields.Any(f => f.width != null);
        int nextBit = 0, unitSize = 0, unitEnd = 0;
        bool packed = record.Pack != null;
        foreach (var field in fields)
        {
            var type = ResolveType(field.spec(), record.Scope, record.At);
            if (!type.Native()) throw Problem(record.At, "Managed field in native struct " + record.Name);
            if (type.Record is { } nested) Layout(nested);
            if (field.width != null)
            {
                int bytes = type.Size();
                int width = Dimension(field.width);
                if (type.Tag is < Kind.Byte or > Kind.Nuint ||
                    width < 1 || width > bytes * 8)
                    throw Problem(record.At,"Invalid native bitfield type or width");
                int alignment = Math.Min(pack,bytes);
                if (record.Union) nextBit = unitSize = unitEnd = 0;
                if (target.Microsoft)
                {
                    if (unitSize != bytes || nextBit + width > unitEnd)
                    {
                        nextBit = record.Union ? 0 : (record.Size + alignment - 1) / alignment * alignment * 8;
                        unitSize = bytes;
                        unitEnd = nextBit + bytes * 8;
                    }
                    record.Size = Math.Max(record.Size,unitEnd / 8);
                    if (record.Union) alignment = 1;
                }
                else
                {
                    if (!packed && nextBit % (bytes * 8) + width > bytes * 8)
                        nextBit = (nextBit / (bytes * 8) + 1) * bytes * 8;

                    record.Size = Math.Max(record.Size,(nextBit + width + 7) / 8);
                }
                record.Alignment = Math.Max(record.Alignment,alignment);
                if (!record.Fields.TryAdd(field.ID().GetText(),new(type,nextBit / 8,record.Fields.Count,nextBit % 8,width)))
                    throw Problem(record.At,"Duplicate native field");
                if (record.Size > 1048576) throw Problem(record.At,"Native structure exceeds 1 MiB");
                nextBit += width;
                continue;
            }
            if (field.expr() is { } size)
            {
                int n = Dimension(size);
                if (n <= 0 || n > 1048576 / type.Size()) throw Problem(record.At, "Invalid inline array length");
                type = new(Kind.Inline, Element: new(type), Length: n);
            }
            int align = Math.Min(pack, type.Align());
            record.Alignment = Math.Max(record.Alignment, align);
            if (!record.Union) Pad(align);
            int index = record.Overlay ? record.Fields.Count : record.Parts.Count;
            if (!record.Fields.TryAdd(field.ID().GetText(), new(type, record.Union ? 0 : record.Size, index)))
                throw Problem(record.At, "Duplicate native field");
            record.Parts.Add(type);
            record.Size = record.Union ? Math.Max(record.Size,type.Size()) : record.Size + type.Size();
            nextBit = record.Size * 8;
            unitSize = 0;
            if (record.Size > 1048576) throw Problem(record.At, "Native structure exceeds 1 MiB");
        }
        Pad(record.Alignment);
        if (record.Overlay)
        {
            record.Parts.Clear();
            record.Parts.Add(new(Kind.Inline,Element:new(Kind.Byte),Length:record.Size));
        }
        record.Visiting = false;
    }
}
