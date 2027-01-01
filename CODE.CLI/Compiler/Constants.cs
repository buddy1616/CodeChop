using System.Numerics;
using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

public sealed partial class Compilation
{
    static bool IntegralConstant(Constant c, out long number)
    {
        number = 0;
        return c.Type.Tag is (>= Kind.Char and <= Kind.Nuint) or Kind.Enum && long.TryParse(c.Data,out number);
    }

    // A | B, !A and qualified enum members can also be parsed as type
    // expressions. Prefer the type grammar unless the first name denotes data.
    Constant? AmbiguousConstant(SpecContext syntax, string scope, Location at)
    {
        var text = syntax.GetText();
        if (text.IndexOfAny(['<','[',',']) >= 0) return null;
        var first = text.TrimStart('!','(').Split(')','&','|')[0];
        if (first.Length == 0 || types.ContainsKey(first)) return null;
        ExpandName(scope,first,at,out var alias);
        if (alias?.Literal == null && (!first.Contains('.') ||
            LookupNames(scope,Parent(first),at,enums.ContainsKey).Length != 1)) return null;
        var tokens = new Antlr4.Runtime.CommonTokenStream(new CodeLexer(new Antlr4.Runtime.AntlrInputStream(text)));
        var parser = new CodeParser(tokens);
        parser.RemoveErrorListeners();
        var expression = parser.expr();
        if (parser.NumberOfSyntaxErrors != 0 || tokens.LA(1) != -1) throw Problem(at,"Invalid constant expression");
        return EvaluateConstant(expression,scope,at);
    }

    Constant EvaluateConstant(ExprContext expression, string scope, Location at)
    {
        // Use the normal promotion, visibility and conversion rules without emitting a function.
        var binder = new Binder(this, new Function(Join(scope, "#constant"), at, Kind.Void, [], null, null));
        return binder.ConstantExpression(expression);
    }

    sealed partial class Binder
    {
        public Constant ConstantExpression(ExprContext node)
        {
            void Validate(ExprContext e)
            {
                if (e is MemberContext member && member.arguments() == null) { Validate(member.expr()); return; }
                if (e is not (LiteralContext or VariableContext or BinaryContext or LayoutContext or
                    ParenContext or CastContext))
                {
                    if (e is not UnaryContext unary || unary.op.Text is not ("!" or "-" or "~"))
                        throw Fail(e, "Expected constant expression");
                }
                foreach (var child in e.children.OfType<ExprContext>()) Validate(child);
            }
            Validate(node);
            BindingError Invalid() => Fail(node, "Invalid constant expression");
            static bool Real(CodeType t) => t.Tag is Kind.Float or Kind.Double;
            static BigInteger Integer(Constant c) => c.Type == Kind.Bool ? (c.Data == "true" ? 1 : 0) : BigInteger.Parse(c.Data);
            static double Floating(Constant c) => !Real(c.Type) ? (double)Integer(c) :
                c.Data == "0.0" ? 0 : BitConverter.Int64BitsToDouble(Convert.ToInt64(c.Data,16));
            static Constant Boolean(bool value) => new(Kind.Bool, value ? "true" : "false");
            Constant Float(CodeType t, double n)
            {
                if (t == Kind.Float) n = (float)n;
                if (!double.IsFinite(n)) throw Invalid();
                return new(t, $"0x{BitConverter.DoubleToInt64Bits(n):X16}");
            }
            Constant Integral(CodeType t, BigInteger n, bool cast = false)
            {
                var modulus = BigInteger.One << (8 * t.Size());
                var limit = t.Tag.Unsigned() ? modulus : modulus / 2;
                if (cast) n = ((n % modulus) + modulus) % modulus;
                if (cast && n >= limit) n -= modulus;
                if (n >= limit || n < limit - modulus) throw Fail(node, "Constant out of range");
                return new(t, n.ToString());
            }
            Constant Fold(Value v)
            {
                if (v is Constant c) return c;
                if (v is Refine r) return new(r.Type, Fold(r.Source).Data);
                if (v is ConvertValue conversion)
                {
                    var src = Fold(conversion.Source);
                    if (Real(v.Type)) return Float(v.Type, Floating(src));
                    return Integral(v.Type, Real(src.Type) ? new BigInteger(Floating(src)) : Integer(src), true);
                }
                if (v is not Operation op) throw Invalid();
                var a = Fold(op.Left);
                if (op.Op == "&&" && a.Data == "false" || op.Op == "||" && a.Data == "true") return a;
                var b = Fold(op.Right);
                if (op.Op is "&&" or "||") return b;
                if (v.Type == Kind.String) return new(Kind.String, a.Data + b.Data);
                if (v.Type == Kind.Bool)
                {
                    int cmp = a.Type.Tag is Kind.String or Kind.Ptr ? string.CompareOrdinal(a.Data,b.Data) :
                        Real(a.Type) ? Floating(a).CompareTo(Floating(b)) : Integer(a).CompareTo(Integer(b));
                    return Boolean(op.Op switch { "==" => cmp == 0, "!=" => cmp != 0, ">" => cmp > 0,
                        ">=" => cmp >= 0, "<" => cmp < 0, "<=" => cmp <= 0, _ => throw Invalid() });
                }
                if (Real(v.Type))
                {
                    double x = Floating(a), y = Floating(b);
                    return Float(v.Type, op.Op switch { "+" => x+y, "-" => x-y, "*" => x*y, "/" => x/y, _ => throw Invalid() });
                }
                var left = Integer(a);
                var right = Integer(b);
                if (op.Op is "<<" or ">>")
                {
                    int count = (int)(right & (8 * v.Type.Size() - 1));
                    return Integral(v.Type,op.Op == "<<" ? left << count : left >> count,true);
                }
                return Integral(v.Type, op.Op switch {
                    "+" => left+right, "-" => left-right, "*" => left*right,
                    "/" when right != 0 => left/right, "%" when right != 0 => left%right,
                    "&" => left & right, "|" => left | right, "^" => left ^ right, _ => throw Invalid()
                });
            }
            return Fold(Expr(node));
        }
    }
}
