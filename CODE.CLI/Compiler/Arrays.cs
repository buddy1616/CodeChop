namespace CODE.Compiler;

// Arrays use the shared count prefix, then a length and an optional element
// cleanup callback. The typed payload begins at the next eight-byte boundary.
sealed partial class LLVM
{
    readonly Dictionary<Kind, CodeType> arrayDrops = [];

    void CheckRange(string valid)
    {
        Runtime("abort", "void", "");
        string fail = Label(), ok = Label();
        Test(valid, ok, fail);
        Mark(fail);
        Line("call void @abort()");
        Line("unreachable");
        Mark(ok);
    }

    string Data(string array) => Temp($"getelementptr i8, ptr {array}, i64 16");

    (string, Action) LocateElement(Element place)
    {
        var array = EmitValue(place.Source);
        var index = EmitValue(place.Index);
        Guard(array);
        var length = Temp($"load i32, ptr {array}");
        CheckRange(Temp($"icmp ult i32 {index}, {length}"));
        var cell = Temp($"getelementptr {TypeOf(place.Type)}, ptr {Data(array)}, i32 {index}");
        return (cell, () => Release(place.Source.Type, array));
    }

    void EachCell(string array, CodeType type, Action<string> action)
    {
        var data = Data(array);
        var length = Temp($"load i32, ptr {array}");
        string start = Label(), check = Label(), body = Label(), done = Label(), next = "%next" + serial++;
        Jump(start);
        Mark(start);
        Jump(check);
        Mark(check);
        var index = Temp($"phi i32 [0, %{start}], [{next}, %{body}]");
        Test(Temp($"icmp ult i32 {index}, {length}"), body, done);
        Mark(body);
        action(Temp($"getelementptr {TypeOf(type)}, ptr {data}, i32 {index}"));
        Line($"{next} = add i32 {index}, 1");
        Jump(check);
        Mark(done);
    }

    string NewArray(ArrayNew expression)
    {
        var element = expression.Definition.Element;
        var type = TypeOf(element);
        var length = EmitValue(expression.Length);
        CheckRange(Temp($"icmp sge i32 {length}, 0"));
        var size = Temp($"getelementptr {type}, ptr null, i32 {length}");
        var bytes = Temp($"ptrtoint ptr {size} to i64");
        var array = AllocateBytes(Temp($"add i64 {bytes}, 16"));
        Line($"store i32 {length}, ptr {array}");
        var cleanup = "null";
        if (element.Counted)
        {
            arrayDrops[element.Tag] = element;
            cleanup = "@array.release." + element.Tag;
        }
        Line($"store ptr {cleanup}, ptr {Temp($"getelementptr ptr, ptr {array}, i64 1")}");
        if (expression.Items.Length == 0)
        {
            var initial = element == Kind.String ? Literal("") : "zeroinitializer";
            EachCell(array, element, cell => Line($"store {type} {initial}, ptr {cell}"));
        }
        else
        {
            var data = Data(array);
            for (int i = 0; i < expression.Items.Length; i++)
            {
                var cell = Temp($"getelementptr {type}, ptr {data}, i32 {i}");
                Line($"store {Typed(expression.Items[i])}, ptr {cell}");
            }
        }
        return array;
    }

    void ArrayHelpers()
    {
        foreach (var (kind, type) in arrayDrops)
        {
            code.AppendLine($"define internal void @array.release.{kind}(ptr %array) {{");
            EachCell("%array", type, cell => Release(type, Temp($"load ptr, ptr {cell}")));
            Line("ret void");
            code.AppendLine("}");
        }
    }
}
