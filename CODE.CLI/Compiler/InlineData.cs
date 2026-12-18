using Antlr4.Runtime;
using System.Text.RegularExpressions;
using static CODE.Compiler.CodeParser;

namespace CODE.Compiler;

public sealed partial class Compilation
{
    readonly Dictionary<IToken, (string Name, string Text)> dataBlocks = [];
    string MacroName(MacroContext node) => node.ID()?.GetText() ?? dataBlocks[node.DATA_BLOCK().Symbol].Name;

    void ReadData(IToken token)
    {
        var at = new Location(file, token.Line, token.Column + 1);
        var raw = token.Text;
        var start = raw.IndexOf('\n') + 1;
        var header = Regex.Match(start == 0 ? raw : raw[..(start - 1)], @"^[ \t]*<<DATA[ \t]+as[ \t]+([A-Za-z_][A-Za-z_0-9]*)[ \t]*\r?$");
        var name = header.Groups[1].Value;
        if (!header.Success || new CodeLexer(new AntlrInputStream(name)).NextToken().Type != CodeLexer.ID)
        {
            Errors.Add(new(at, "Invalid data identifier. Expected <<DATA as name"));
            return;
        }
        var end = raw.EndsWith('\n') ? raw.Length - 1 : raw.Length;
        var close = raw.LastIndexOf('\n', end - 1) + 1;
        if (start == 0 || close < start || raw[close..end].Trim(' ', '\t', '\r') != "<<EOF")
        {
            Errors.Add(new(at, "Unterminated data block " + name + ". Expected <<EOF on its own line"));
            return;
        }
        var payload = raw[start..close];
        if (payload.Contains('\0')) Errors.Add(new(at, "CODE strings cannot contain a zero byte"));
        dataBlocks[token] = (name, payload);
    }
}
