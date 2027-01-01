namespace CODE.Compiler;

public enum Kind { Void, Bool, Char, Byte, Sbyte, Short, Ushort, Int, Uint, Long, Ulong, Nint, Nuint, Float, Double, String, Ptr, Object, Array, Enum, Record, Pointer, NativeFn, Inline, Ref }
public readonly record struct CodeType(Kind Tag, ClassDef? Class = null, Formula? Constraint = null, ArrayDef? Array = null, EnumDef? Enum = null, NativeRecord? Record = null, ArrayDef? Element = null, int Length = 0, NativeSignature? Signature = null)
{
    public static implicit operator CodeType(Kind kind) => new(kind);
    public CodeType Referent => Tag == Kind.Ref ? Element!.Element : this;
    public CodeType ByRef(bool enabled) => enabled ? new(Kind.Ref, Element: new(this)) : this;
    public bool Counted => Tag is Kind.String or Kind.Object or Kind.Array;
    public override string ToString() => Tag switch
    {
        Kind.Ptr => "Pointer",
        Kind.Pointer => $"Pointer<{Element!.Element}>",
        Kind.Inline => $"{Element!.Element}[{Length}]",
        Kind.Ref => $"ref {Referent}",
        _ => Record?.Name ?? Signature?.Name ?? Array?.ToString() ?? Enum?.Name ?? Class?.Name ?? Constraint?.ToString() ?? Tag.ToString()
    };
}

// A field index is local to its declaring layout. Each base occurrence
// has its own layout path, including repeated ancestors.
public sealed class ClassDef
{
    public ClassDef(string name, Location at)
    {
        Name = name;
        Initialize = new(name + ".#init", at, Kind.Void, [], null, this);
    }

    public string Name { get; }
    public Function? Callable;
    public bool IsStruct { get; init; }
    public CodeType Type => new(Kind.Object, this);
    public List<Field> Fields { get; } = [];
    public List<Function> Constructors { get; } = [];
    public List<Function> Methods { get; } = [];
    public List<Super> Bases { get; } = [];
    public View Root { get; set; } = null!;
    public List<string> Missing { get; } = [];
    public Function Initialize { get; }
}
public record Field(ClassDef Owner, int Index, string Name, CodeType Type);
public record Parameter(string Name, CodeType Type);
public record Import(string Windows, string Linux, string Convention, string Export, bool Variadic = false);
public sealed class Function(string name, Location at, CodeType result, Parameter[] parameters,
    Import? import, ClassDef? owner)
{
    public string Name { get; } = name;
    public Location At { get; } = at;
    public CodeType Result { get; set; } = result;
    public Parameter[] Parameters { get; } = parameters;
    public Import? Import { get; } = import;
    public ClassDef? Owner { get; } = owner;
    internal string? Symbol;
    internal string? Boundary;
    public bool HandlesExceptions;
    public bool Contract { get; init; }
    public int Slot { get; set; }
    public string MethodName => Name[(Name.LastIndexOf('.') + 1)..];
    public string Signature => MethodName + "(" + string.Join(",", Parameters.Select(p => p.Type.ToString())) + ")";
    public HashSet<ClassDef> Allocations { get; } = [];
    public HashSet<Function> VirtualCalls { get; } = [];
    public List<Slot> Slots { get; } = [];
    public List<Step> Body { get; } = [];
    public HashSet<Function> Calls { get; } = [];
}
public sealed class Slot(int id, CodeType type)
{
    public string? DebugName;
    public int Id => id;
    public bool IsRef => type.Tag == Kind.Ref;
    public CodeType Type => type.Referent;
    public bool AddressTaken;
    public bool BorrowsFrame;
    public Field? Box;
    public CodeType Storage => Box?.Owner.Type ?? type;
}
public abstract record Value(CodeType Type) { public Location? Site { get; init; } }
public record Constant(CodeType Kind, string Data) : Value(Kind);
public abstract record Place(CodeType StorageType) : Value(StorageType);
public record Load(Slot Slot) : Place(Slot.Type);
public record Member(Value Receiver, Field Field) : Place(Field.Type);
public record ConvertValue(Kind Kind, Value Source) : Value(Kind);
public record Operation(Kind Kind, string Op, Value Left, Value Right) : Value(Kind);
public record Invoke(Function Target, Value[] Arguments, Value? Receiver = null, bool Virtual = false) : Value(Target.Result);
public record Refine(Value Source, CodeType Target) : Value(Target);
public record Inspect(Value Source, Formula Test) : Value(Kind.Bool);
public record Route(View Path, Function? Method = null, Field? Field = null);
public record ProjectView(Value Source, ClassDef Target, Dictionary<ClassDef, Route> Routes, Route[] Choices) : Value(Target.Type);
public record Adjust(Value Source, View Path, bool Qualified = false) : Value(Path.Class.Type);
public record FieldInit(Field Field, View? Path, Value Value);
public record Construct(ClassDef Class, Function Constructor, Value[] Arguments) : Value(Class.Type)
{
    public List<FieldInit> Fields { get; } = [];
}
public record Failure(Location At, string Error, string Message, (string Label, Value Number)[] Details) : Step;
public record ByteAt(Value Buffer, Value Index) : Place(Kind.Int);
public record Previous(CodeType Kind) : Value(Kind);
public record Update(Place Target, Value Source, bool Postfix) : Value(Target.Type);
public abstract record Step;
public record Declare(Slot Slot, Value Source) : Step;
public record Store(Place Target, Value Source) : Step;
public record Evaluate(Value Expression) : Step;
public record Return(Value? Expression) : Step;
public record Branch(Value Test, List<Step> Yes, List<Step> No) : Step;
public record Loop(Value Test, List<Step> Body, List<Step> Update, bool PostTest) : Step;
public record Transfer(bool Break) : Step;
public record Scope(List<Step> Steps) : Step;

public record ArrayDef(CodeType Element)
{
    public override string ToString() => Element + "[]";
    public CodeType Type => new(Kind.Array, Array: this);
}
public record EnumDef(string Name, Dictionary<string, int> Values)
{
    public CodeType Type => new(Kind.Enum, Enum: this);
}
public record ArrayNew(ArrayDef Definition, Value Length, Value[] Items) : Value(Definition.Type);
public record ArrayLength(Value Source) : Value(Kind.Int);
public record Element(Value Source, Value Index) : Place(Source.Type.Array!.Element);

public record TryBlock(List<Step> Body, List<CatchBlock> Catches, List<Step> Final, Slot Suspended) : Step;
public record CatchBlock(ClassDef Class, Slot Variable, List<Step> Body);
public record Raise(Value Exception, Location At, bool Rethrow) : Step;
public record Cell(Slot Variable) : Value(Variable.Box!.Owner.Type);
public record Closure(ClassDef Class, List<FieldInit> Captures) : Value(Class.Type);
public record PointerOffset(Value Address, Value Offset) : Value(Kind.Ptr);
public record FormatValue(Value Source) : Value(Kind.String);
public record RefArgument(Place Target) : Value(Target.Type.ByRef(true));
public record CheckedCast(Value Source, CodeType Destination) : Value(Destination);
public record ParseValue(Value Source, CodeType Destination) : Value(Destination);
