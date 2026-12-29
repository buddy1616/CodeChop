namespace CODE.Compiler;

sealed partial class LLVM
{
    bool parseInteger, parseReal;

    string ParsePrimitive(ParseValue cast)
    {
        var text = EmitValue(cast.Source);
        Guard(text);
        var type = cast.Type;
        string Equal(string literal)
        {
            Runtime("strcmp", "i32", "ptr, ptr");
            var cmp = Temp($"call i32 @strcmp(ptr {text}, ptr {Literal(literal)})");
            return Temp($"icmp eq i32 {cmp}, 0");
        }

        string valid, value, range = "true";
        if (type == Kind.Bool)
        {
            value = Equal("true");
            valid = Temp($"or i1 {value}, {Equal("false")}");
        }
        else if (type == Kind.Char)
        {
            Runtime("strlen", "i64", "ptr");
            var length = Temp($"call i64 @strlen(ptr {text})");
            var first = Temp($"load i8, ptr {text}");
            var one = Temp($"icmp eq i64 {length}, 1");
            var ascii = Temp($"and i1 {one}, {Temp($"icmp ult i8 {first}, 128")}");
            var pair = Temp($"icmp eq i64 {length}, 2");
            var offset = Temp($"zext i1 {pair} to i64");
            var tail = Temp($"load i8, ptr {Temp($"getelementptr i8, ptr {text}, i64 {offset}")}");
            var lead = Temp($"sub i8 {first}, 194");
            var low = Temp($"sub i8 {tail}, 128");
            var ok = Temp($"and i1 {Temp($"icmp ult i8 {lead}, 2")}, {Temp($"icmp ult i8 {low}, 64")}");
            valid = Temp($"or i1 {ascii}, {Temp($"and i1 {pair}, {ok}")}");
            var decoded = Temp($"add i8 {tail}, {Temp($"shl i8 {lead}, 6")}");
            value = Temp($"select i1 {one}, i8 {first}, i8 {decoded}");
        }
        else if (type.Tag is Kind.Float or Kind.Double)
        {
            parseReal = true;
            var result = Temp($"call {{double,i1,i1}} @code.parse.real(ptr {text})");
            value = Temp($"extractvalue {{double,i1,i1}} {result}, 0");
            valid = Temp($"extractvalue {{double,i1,i1}} {result}, 1");
            var nonzero = Temp($"extractvalue {{double,i1,i1}} {result}, 2");
            if (type == Kind.Float) value = Temp($"fptrunc double {value} to float");
            var operand = $"{TypeOf(type)} {value}";
            var finite = Temp($"and i1 {Temp($"fcmp olt {operand}, 0x7FF0000000000000")}, {Temp($"fcmp ogt {operand}, 0xFFF0000000000000")}");
            var lost = Temp($"and i1 {nonzero}, {Temp($"fcmp oeq {operand}, 0.0")}");
            range = Temp($"and i1 {finite}, {Temp($"xor i1 {lost}, true")}");
        }
        else
        {
            parseInteger = true;
            int bits = type.Size() * 8;
            ulong mask = ulong.MaxValue >> (64 - bits);
            ulong max = type.Tag.Unsigned() ? mask : mask >> 1;
            ulong negative = type.Tag.Unsigned() ? 0 : max + 1;
            var result = Temp($"call {{i64,i1,i1}} @code.parse.int(ptr {text}, i64 {max}, i64 {negative})");
            value = Temp($"extractvalue {{i64,i1,i1}} {result}, 0");
            valid = Temp($"extractvalue {{i64,i1,i1}} {result}, 1");
            range = Temp($"extractvalue {{i64,i1,i1}} {result}, 2");
            if (bits < 64) value = Temp($"trunc i64 {value} to i{bits}");
            if (type.Enum != null)
                foreach (var member in type.Enum.Values)
                {
                    var named = Equal(member.Key);
                    value = Temp($"select i1 {named}, i32 {member.Value}, i32 {value}");
                    valid = Temp($"or i1 {named}, {valid}");
                }
        }
        Release(Kind.String, text);
        Check(valid, "InvalidCast", $"Malformed string for {type}.");
        Check(range, "InvalidCast", $"String value out of range for {type}.");
        return value;
    }

    void EmitParsers()
    {
        // Compare against the destination limit before multiplying. The magnitude
        // of the signed minimum and all 64 unsigned bits remain representable.
        if (parseInteger) code.AppendLine("""
            define internal {i64,i1,i1} @code.parse.int(ptr %text, i64 %max, i64 %negative) {
            entry:
              %first = load i8, ptr %text
              %minus = icmp eq i8 %first, 45
              %plus = icmp eq i8 %first, 43
              %sign = or i1 %minus, %plus
              %skip = zext i1 %sign to i64
              %start = getelementptr i8, ptr %text, i64 %skip
              %limit = select i1 %minus, i64 %negative, i64 %max
              %unsignedNegative = icmp eq i64 %limit, 0
              %cut = udiv i64 %limit, 10
              %last = urem i64 %limit, 10
              br label %digit
            digit:
              %p = phi ptr [ %start, %entry ], [ %next, %more ]
              %n = phi i64 [ 0, %entry ], [ %sum, %more ]
              %c = load i8, ptr %p
              %d = sub i8 %c, 48
              %decimal = icmp ult i8 %d, 10
              br i1 %decimal, label %check, label %invalid
            check:
              %v = zext i8 %d to i64
              %large = icmp ugt i64 %n, %cut
              %equal = icmp eq i64 %n, %cut
              %excess = icmp ugt i64 %v, %last
              %edge = and i1 %equal, %excess
              %overflow = or i1 %large, %edge
              %bad = or i1 %overflow, %unsignedNegative
              br i1 %bad, label %range, label %more
            more:
              %ten = mul i64 %n, 10
              %sum = add i64 %ten, %v
              %next = getelementptr i8, ptr %p, i64 1
              %peek = load i8, ptr %next
              %end = icmp eq i8 %peek, 0
              br i1 %end, label %done, label %digit
            done:
              %negated = sub i64 0, %sum
              %value = select i1 %minus, i64 %negated, i64 %sum
              %result = insertvalue {i64,i1,i1} {i64 0,i1 true,i1 true}, i64 %value, 0
              ret {i64,i1,i1} %result
            invalid:
              ret {i64,i1,i1} {i64 0,i1 false,i1 true}
            range:
              ret {i64,i1,i1} {i64 0,i1 true,i1 false}
            }
            """);
        if (!parseReal) return;

        Runtime("strlen", "i64", "ptr");
        Runtime("strspn", "i64", "ptr, ptr");
        Runtime("strcspn", "i64", "ptr, ptr");
        // A private C numeric locale avoids reading or changing process locale.
        var crt = target.Windows ? "ucrtbase.dll" : target.CRuntime;
        var create = target.Windows ? "_create_locale" : "newlocale";
        var parse = target.Windows ? "_strtod_l" : "strtod_l";
        var free = target.Windows ? "_free_locale" : "freelocale";
        Register(crt, create, $"ptr @{create}({(target.Windows ? "i32, ptr" : "i32, ptr, ptr")})");
        Register(crt, parse, $"double @{parse}(ptr, ptr, ptr)");
        Register(crt, free, $"void @{free}(ptr)");
        var args = target.Windows ? $"i32 4, ptr {Literal("C")}" : $"i32 2, ptr {Literal("C")}, ptr null";
        code.AppendLine($$"""
            define internal {double,i1,i1} @code.parse.real(ptr %text) {
              %end = alloca ptr
              %length = call i64 @strlen(ptr %text)
              %span = call i64 @strspn(ptr %text, ptr {{Literal("0123456789+-.eE")}})
              %allowed = icmp eq i64 %length, %span
              %some = icmp ne i64 %length, 0
              %syntax = and i1 %allowed, %some
              %locale = call ptr @{{create}}({{args}})
              %ok = icmp ne ptr %locale, null
              br i1 %ok, label %convert, label %invalid
            convert:
              %number = call double @{{parse}}(ptr %text, ptr %end, ptr %locale)
              call void @{{free}}(ptr %locale)
              %after = load ptr, ptr %end
              %expected = getelementptr i8, ptr %text, i64 %length
              %complete = icmp eq ptr %after, %expected
              %valid = and i1 %syntax, %complete
              %digit = call i64 @strcspn(ptr %text, ptr {{Literal("123456789")}})
              %exp = call i64 @strcspn(ptr %text, ptr {{Literal("eE")}})
              %nonzero = icmp ult i64 %digit, %exp
              %a = insertvalue {double,i1,i1} poison, double %number, 0
              %b = insertvalue {double,i1,i1} %a, i1 %valid, 1
              %result = insertvalue {double,i1,i1} %b, i1 %nonzero, 2
              ret {double,i1,i1} %result
            invalid:
              ret {double,i1,i1} zeroinitializer
            }
            """);
    }
}
