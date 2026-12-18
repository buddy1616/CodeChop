namespace CODE.StandardLibrary;

public static class ConsoleApi
{
    public const string WriteLine = "Console.WriteLine";
    public const string Runtime = """
        declare i32 @puts(ptr)
        define internal void @writeLine(ptr %text) {
          call i32 @puts(ptr %text)
          ret void
        }
        """;
}
