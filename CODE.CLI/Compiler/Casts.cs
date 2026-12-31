using Antlr4.Runtime;

namespace CODE.Compiler;

public sealed partial class Compilation
{
    sealed partial class Binder
    {
        Value ExplicitCast(ParserRuleContext node, CodeType target, Value value)
        {
            var source = value.Type;
            var at = At(node);
            if (target == Kind.Void || source == Kind.Void) throw Fail(node, "Cannot cast void");
            if (source == target) return value;
            if (!index.target.Hosted && (source == Kind.String || target == Kind.String))
                throw Fail(node, "String parsing and formatting require a hosted runtime");
            if (target == Kind.String && Formattable(source)) return Format(value);
            if (source == Kind.String && Formattable(target))
            {
                fn.HandlesExceptions |= index.ExceptionClass("InvalidCastException") != null;
                return new ParseValue(value, target);
            }
            if (Formattable(source) && Formattable(target) && source != Kind.String && target != Kind.String)
            {
                if (source.Enum != null) value = new Refine(value, Kind.Int);
                if (target == Kind.Bool)
                    return new Operation(Kind.Bool, "!=", value, new Constant(value.Type, value.Type.Tag is Kind.Float or Kind.Double ? "0.0" : "0"));
                if (target.Enum != null) return new Refine(new ConvertValue(Kind.Int, value), target);
                return new ConvertValue(target.Tag, value);
            }
            if (Rank(value, target) >= 0) return Coerce(at, value, target);
            static bool AddressType(CodeType t) => t.PointerLike() || t.Signature != null;
            static bool Word(CodeType t) => t.Tag is Kind.Long or Kind.Ulong or Kind.Nint or Kind.Nuint;
            if (AddressType(source) && (AddressType(target) || Word(target)) || Word(source) && AddressType(target))
                return new NativeCast(value, target);
            if (source.Tag != Kind.Object || target.Tag != Kind.Object)
                throw Fail(node, $"Unsupported cast from {source} to {target}");

            var from = Formula.Of(source);
            var to = Formula.Of(target);
            // Include specializations discovered later, just like constraint projections.
            index.projections.Add(() =>
            {
                bool possible = false;
                foreach (var cls in index.classes.Values.Where(c => c.Missing.Count == 0 && from.Matches(c) && to.Matches(c)))
                {
                    possible = true;
                    if (target.Class == null) continue;
                    var paths = cls.Root.Tree().Where(p => p.Class == target.Class).ToArray();
                    if (paths.Length != 1) throw Ambiguous(at, "cast to " + target, paths.Select(p => p.Label));
                }
                if (!possible && !index.Modular) throw Problem(at, $"Impossible cast from {source} to {target}");
            });
            fn.HandlesExceptions |= index.ExceptionClass("InvalidCastException") != null;
            return new CheckedCast(value, target);
        }
    }
}
