using Antlr4.Runtime;
using CODE.Compiler;

namespace CODE.LanguageService;

public static class Structure
{
    public static IEnumerable<(int Start, int End)> Pairs(string source)
    {
        var lexer = new CodeLexer(new AntlrInputStream(source));
        lexer.RemoveErrorListeners();
        var stack = new Stack<IToken>();
        foreach (var token in lexer.GetAllTokens())
        {
            if (token.Text is "{" or "(") stack.Push(token);
            else if (token.Text is "}" or ")" && stack.TryPop(out var open) &&
                (open.Text == "{") == (token.Text == "}"))
                yield return (open.StartIndex, token.StartIndex);
        }
    }
}
