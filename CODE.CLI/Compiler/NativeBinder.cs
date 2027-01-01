using Antlr4.Runtime;
using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

public sealed partial class Compilation
{
    sealed partial class Binder
    {
        Value Measure(LayoutContext node)
        {
            var type = index.ResolveType(node.spec(), scopeName, At(node));
            if (!type.Native()) throw Fail(node, "Expected native type");
            if (type.Record != null) index.Layout(type.Record);
            if (node.measure.Text == "offsetof")
            {
                if (node.ID() == null || type.Record == null || !type.Record.Fields.TryGetValue(node.ID().GetText(), out var field))
                    throw Fail(node, "Unknown native field");
                if (field.Width > 0) throw Fail(node,"Bitfields have no byte offset");
                return Number(field.Offset);
            }
            if (node.ID() != null) throw Fail(node, "Unexpected field");
            return Number(node.measure.Text == "sizeof" ? type.Size() : type.Align());
        }

        // Only plain native locals have addressable frame storage. Track
        // direct aliases conservatively, including pointer-bearing records.
        static bool Borrowed(Value? value) => value switch
        {
            AddressOf { Storage: Indirect indirect } => Borrowed(indirect.Address),
            AddressOf => true,
            Load local => local.Slot.BorrowsFrame,
            ShiftPointer shift => Borrowed(shift.Base),
            PointerOffset offset => Borrowed(offset.Address),
            ConvertValue convert => Borrowed(convert.Source),
            NativeCast cast => Borrowed(cast.Source),
            RecordInit record => record.Items.Any(i => Borrowed(i.Value)),
            NativeMember m when m.Type.PointerLike() || m.Type.Record != null => Borrowed(m.Owner),
            _ => false
        };
        Value? Returnable(ParserRuleContext node, Value? value)
        {
            if (Borrowed(value)) throw Fail(node, "Cannot return an address borrowed from this frame");
            return value;
        }
        void TrackBorrow(ParserRuleContext node, Place destination, Value value)
        {
            if (!Borrowed(value)) return;
            Value root = destination;
            while (root is NativeMember member) root = member.Owner;
            if (root is not Load local || local.Slot.IsRef || local.Slot.Box != null)
                throw Fail(node, "Cannot store a borrowed frame address outside a native local");
            local.Slot.BorrowsFrame = true;
        }

        Value Address(ParserRuleContext node, Value value)
        {
            if (value is NativeMember { Field.Width: > 0 }) throw Fail(node,"Cannot take the address of a bitfield");
            var root = value;
            while (root is NativeMember m) root = m.Owner;
            if (root is Load local && local.Type.Native() && !local.Slot.IsRef && local.Slot.Box == null)
                local.Slot.AddressTaken = true;
            else if (root is not Indirect) throw Fail(node, "Address requires an uncaptured native local or native memory");
            if (value is not Place storage) throw Fail(node, "Expected addressable storage");
            return new AddressOf(storage, Pointer(storage.Type, At(node)));
        }

        Value Offset(ParserRuleContext node, Value pointer, Value offset, bool negative = false)
        {
            var amount = Require(node, offset, Kind.Long);
            if (negative) amount = new Operation(Kind.Long, "-", new Constant(Kind.Long, "0"), amount);
            if (pointer.Type == Kind.Ptr) return new PointerOffset(pointer, amount);
            return new ShiftPointer(pointer, amount, pointer.Type);
        }

        Value InteropCall(ParserRuleContext node, string name, TypeArgsContext? types, ExprContext[] args)
        {
            if (args.Length != 1) throw Fail(node, "Expected one native operand");
            if (name == "releaseCallback")
            {
                var callback = Expr(args[0]);
                if (callback.Type.Signature == null) throw Fail(node, "Expected native callback");
                return new ReleaseCallback(callback);
            }
            if (types?.spec().Length != 1) throw Fail(node, "Expected one native type argument");
            var target = index.ResolveType(types.spec(0), scopeName, At(node));
            var signature = target.Signature?.Contract ?? throw Fail(node, "Expected native callback type");
            var managed = index.Callback(signature.Parameters.Select(p => p.Type).ToArray(), signature.Result, At(node));
            var value = Expected(args[0], managed.Type);
            fn.VirtualCalls.Add(managed.Callable!);
            return new RegisterCallback(target, value);
        }

        Value NativeInvoke(ParserRuleContext node, Value reference, Value[] values)
        {
            var contract = reference.Type.Signature!.Contract;
            if (values.Length != contract.Parameters.Length) throw Fail(node, "Native argument count mismatch");
            return new NativeCall(reference, Arguments(At(node), contract, values));
        }
    }
}
