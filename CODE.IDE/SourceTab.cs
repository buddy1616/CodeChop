using System.Xml;
using Avalonia.Controls;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Highlighting;
using AvaloniaEdit.Highlighting.Xshd;
using AvaloniaEdit.Indentation.CSharp;
using CODE.LanguageService;

namespace CODE.IDE;

class SourceTab : TabItem
{
    protected override Type StyleKeyOverride => typeof(TabItem);
    public Document File { get; }
    public TextEditor Editor { get; } = new()
    {
        ShowLineNumbers = true,
        FontSize = 15,
        Padding = new(8),
        FontFamily = new FontFamily("Cascadia Mono,Consolas,DejaVu Sans Mono,monospace")
    };
    public bool Dirty => Editor.IsModified;
    List<(int Start, int End)> pairs = [];

    public SourceTab(string path)
    {
        File = new(path);
        Content = Editor;
        Editor.Text = File.Text;
        Editor.IsModified = false;
        Editor.Options.ConvertTabsToSpaces = true;
        Editor.TextArea.IndentationStrategy = new CSharpIndentationStrategy(Editor.Options);
        Editor.TextChanged += (_, _) => RefreshTitle();
        RefreshTitle();
        if (path.EndsWith(".code"))
        {
            using var reader = XmlReader.Create(new StringReader("""
                <SyntaxDefinition name="CODE" xmlns="http://icsharpcode.net/sharpdevelop/syntaxdefinition/2008">
                  <RuleSet>
                    <Span foreground="#509C79" begin="//"/>
                    <Span foreground="#509C79" begin="/\*" end="\*/" multiline="true"/>
                    <Span foreground="#D67840" begin="&quot;" end="&quot;"><RuleSet><Rule>\\.</Rule></RuleSet></Span>
                    <Keywords foreground="#548CDE" fontWeight="bold">
                      <Word>class</Word><Word>void</Word><Word>var</Word><Word>new</Word><Word>string</Word>
                    </Keywords>
                    <Keywords foreground="#1BA09A"><Word>Console</Word></Keywords>
                  </RuleSet>
                </SyntaxDefinition>
                """));
            Editor.SyntaxHighlighting = HighlightingLoader.Load(reader, HighlightingManager.Instance);
            var manager = FoldingManager.Install(Editor.TextArea);
            void Update()
            {
                var text = Editor.Text;
                pairs = Structure.Pairs(text).OrderBy(p => p.Start).ToList();
                manager.UpdateFoldings(pairs.Where(p => text[p.Start] == '{' &&
                    text.AsSpan(p.Start, p.End - p.Start).Contains('\n'))
                    .Select(p => new NewFolding(p.Start, p.End + 1)), -1);
            }
            Editor.TextChanged += (_, _) => Update();
            Update();
        }
        else Editor.SyntaxHighlighting = HighlightingManager.Instance.GetDefinitionByExtension(
            path.EndsWith("proj") || path.EndsWith(".slnx") ? ".xml" : Path.GetExtension(path));
    }

    public void Match()
    {
        int offset = Editor.CaretOffset;
        foreach (var (start, end) in pairs)
        {
            if (offset != start && offset != end && offset != start + 1 && offset != end + 1) continue;
            Editor.Select(offset == start || offset == start + 1 ? end : start, 1);
            Editor.ScrollToLine(Editor.Document.GetLineByOffset(Editor.SelectionStart).LineNumber);
            Editor.Focus();
            return;
        }
    }

    public void RefreshTitle()
    {
        Header = Path.GetFileName(File.Path) + (Dirty ? " •" : "");
        ToolTip.SetTip(this, File.Path);
    }

    public void Save()
    {
        if (Dirty) File.Save(Editor.Text);
        Editor.IsModified = false;
        RefreshTitle();
    }
}
