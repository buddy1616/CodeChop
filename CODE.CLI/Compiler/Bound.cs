namespace CODE.Compiler;

// The backend only sees typed operations and resolved function references.
public enum Kind { Void, Bool, Char, Int, Long, Float, Double, String, Ptr }
public record Parameter(string Name, Kind Type);
public record Import(string Windows, string Linux, string Convention, string Export);
public sealed class Function(string name, Location at, Kind result, Parameter[] parameters,
    Import? import, bool instance)
{
    public string Name { get; } = name;
    public Location At { get; } = at;
    public Kind Result { get; } = result;
    public Parameter[] Parameters { get; } = parameters;
    public Import? Import { get; } = import;
    public bool Instance { get; } = instance;
    public List<Slot> Slots { get; } = [];
    public List<Step> Body { get; } = [];
    public HashSet<Function> Calls { get; } = [];
}
public record Slot(int Id, Kind Type);
public abstract record Value(Kind Type);
public record Constant(Kind Kind, string Data) : Value(Kind);
public record Load(Slot Slot) : Value(Slot.Type);
public record ConvertValue(Kind Kind, Value Source) : Value(Kind);
public record Operation(Kind Kind, string Op, Value Left, Value Right) : Value(Kind);
public record Invoke(Function Target, Value[] Arguments) : Value(Target.Result);
public record ByteAt(Value Buffer, Value Index) : Value(Kind.Int);
public abstract record Step;
public record Store(Slot Slot, Value Source) : Step;
public record StoreByte(ByteAt Address, Value Source) : Step;
public record Evaluate(Value Expression) : Step;
public record Return(Value? Expression) : Step;
public record Branch(Value Test, List<Step> Yes, List<Step> No) : Step;
public record Loop(Value Test, List<Step> Body) : Step;
