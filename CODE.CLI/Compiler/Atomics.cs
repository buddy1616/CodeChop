using Antlr4.Runtime;
using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

record StartWorker(Value Callback) : Value(Kind.Ptr);
record AtomicOp(string Op, Place? Storage, Value[] Inputs, string Order, CodeType Result) : Value(Result);

public sealed partial class Compilation
{
    sealed partial class Binder
    {
        static readonly HashSet<string> AtomicNames = [
            "atomicLoad","atomicStore","atomicExchange","atomicCompareExchange",
            "atomicAdd","atomicSubtract","atomicIncrement","atomicDecrement","atomicFence"
        ];

        Value BindAtomic(ParserRuleContext node, string op, ExprContext[] args)
        {
            int count = op switch
            {
                "atomicFence" => 0,
                "atomicLoad" or "atomicIncrement" or "atomicDecrement" => 1,
                "atomicCompareExchange" => 3,
                _ => 2
            };
            string order = "seq_cst";
            if (args.Length == count + 1)
            {
                if (Expr(args[^1]) is not Constant c || c.Type != Kind.Int && c.Type.Enum == null)
                    throw Fail(node, "Expected constant atomic memory order");
                order = c.Data switch
                {
                    "0" => "seq_cst",
                    "1" => "monotonic",
                    "2" => "acquire",
                    "3" => "release",
                    "4" => "acq_rel",
                    _ => throw Fail(node, "Invalid memory order")
                };
            }
            else if (args.Length != count) throw Fail(node, "Wrong atomic argument count");
            if (op == "atomicLoad" && order is "release" or "acq_rel" ||
                op == "atomicStore" && order is "acquire" or "acq_rel" ||
                op == "atomicFence" && order == "monotonic")
                throw Fail(node, "Invalid memory order for " + op);
            if (count == 0) return new AtomicOp(op, null, [], order, Kind.Void);
            if (Expr(args[0]) is not RefArgument reference)
                throw Fail(node, "Atomic storage requires ref");
            var place = reference.Target;
            var type = place.Type;
            if (type.Tag is < Kind.Char or > Kind.Nuint)
                throw Fail(node, "Atomic storage requires a native integer scalar");
            var inputs = args[1..count].Select(e => Expected(e, type)).ToArray();
            if (op is "atomicIncrement" or "atomicDecrement") inputs = [new Constant(type, "1")];
            return new AtomicOp(op, place, inputs, order, op == "atomicStore" ? Kind.Void : type);
        }
    }
}

sealed partial class LLVM
{
    string EmitAtomic(AtomicOp atom)
    {
        if (atom.Storage is not { } storage)
        {
            Line("fence " + atom.Order);
            return "";
        }
        var (address, done) = Locate(storage);
        var size = storage.Type.Size();
        var type = TypeOf(storage.Type);
        if (size > 1 && storage is not Load { Slot.IsRef: false })
        {
            var bits = Temp($"ptrtoint ptr {address} to i64");
            var low = Temp($"and i64 {bits}, {size - 1}");
            Check(Temp($"icmp eq i64 {low}, 0"), "InvalidNativeOperation", "Misaligned atomic storage.");
        }
        var args = atom.Inputs.Select(EmitValue).ToArray();
        var order = atom.Order;
        string result = "";
        switch (atom.Op)
        {
            case "atomicLoad":
                result = Temp($"load atomic {type}, ptr {address} {order}, align {size}");
                break;
            case "atomicStore":
                Line($"store atomic {type} {args[0]}, ptr {address} {order}, align {size}");
                break;
            case "atomicCompareExchange":
                var failure = order switch { "acq_rel" => "acquire", "release" => "monotonic", _ => order };
                var pair = Temp($"cmpxchg ptr {address}, {type} {args[0]}, {type} {args[1]} {order} {failure}, align {size}");
                result = Temp($"extractvalue {{{type}, i1}} {pair}, 0");
                break;
            default:
                var instruction = atom.Op switch
                {
                    "atomicExchange" => "xchg",
                    "atomicAdd" or "atomicIncrement" => "add",
                    _ => "sub"
                };
                result = Temp($"atomicrmw {instruction} ptr {address}, {type} {args[0]} {order}, align {size}");
                if (instruction != "xchg") result = Temp($"{instruction} {type} {result}, {args[0]}");
                break;
        }
        done();
        return result;
    }
}
