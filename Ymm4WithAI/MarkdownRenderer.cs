using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Ymm4WithAI;

internal static partial class MarkdownRenderer
{
    private static readonly FontFamily MonoFont = new("Consolas, Meiryo UI, Courier New");
    private static readonly Brush CodeBackground = new SolidColorBrush(Color.FromArgb(0x24, 0x80, 0x80, 0x80));
    private static readonly Brush QuoteBorder = new SolidColorBrush(Color.FromArgb(0x70, 0x80, 0x80, 0x80));
    private static readonly Brush TableBorder = new SolidColorBrush(Color.FromArgb(0x45, 0x80, 0x80, 0x80));
    private static readonly Brush TableHeaderBackground = new SolidColorBrush(Color.FromArgb(0x20, 0x80, 0x80, 0x80));
    private static readonly Brush LinkBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x9E, 0xFF));

    [GeneratedRegex(@"^(\s*)[-*+]\s+(.*)$")]
    private static partial Regex BulletRegex();

    [GeneratedRegex(@"^(\s*)\d+\.\s+(.*)$")]
    private static partial Regex OrderedRegex();

    [GeneratedRegex(@"^\|?(\s*:?-{2,}:?\s*\|)+\s*:?-{2,}:?\s*\|?$")]
    private static partial Regex TableSeparatorRegex();

    [GeneratedRegex(@"(`[^`]+`|\*\*[^*]+\*\*|~~[^~]+~~|\*[^*\s][^*]*\*|\[[^\]]+\]\((https?://[^\s)]+)\))")]
    private static partial Regex InlineRegex();

    public static RichTextBox CreateView(string markdown)
    {
        var doc = BuildDocument(markdown);
        var box = new RichTextBox(doc)
        {
            IsReadOnly = true,
            IsDocumentEnabled = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        box.PreviewMouseWheel += (sender, e) =>
        {
            if (e.Handled) return;
            e.Handled = true;
            var args = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = sender
            };
            ((sender as FrameworkElement)?.Parent as UIElement)?.RaiseEvent(args);
        };
        return box;
    }

    private static FlowDocument BuildDocument(string markdown)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            TextAlignment = TextAlignment.Left
        };

        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                i++;
                continue;
            }

            // Fenced code block
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                var codeLines = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    codeLines.Add(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++;
                var p = new Paragraph(new Run(string.Join("\n", codeLines)))
                {
                    FontFamily = MonoFont,
                    FontSize = 11.5,
                    Background = CodeBackground,
                    Padding = new Thickness(6, 4, 6, 4),
                    Margin = new Thickness(0, 3, 0, 4)
                };
                doc.Blocks.Add(p);
                continue;
            }

            // Horizontal rule
            var trimmed = line.Trim();
            if (trimmed is "---" or "***" or "___")
            {
                doc.Blocks.Add(new BlockUIContainer(new Border
                {
                    Height = 1,
                    Background = TableBorder,
                    Margin = new Thickness(0, 4, 0, 4)
                }));
                i++;
                continue;
            }

            // Heading
            if (TryParseHeading(line, out int level, out string headingText))
            {
                var p = new Paragraph
                {
                    FontWeight = FontWeights.Bold,
                    FontSize = level switch { 1 => 15, 2 => 13.5, _ => 12.5 },
                    Margin = new Thickness(0, 5, 0, 2)
                };
                AddInlines(p.Inlines, headingText);
                doc.Blocks.Add(p);
                i++;
                continue;
            }

            // Table
            if (line.Contains('|') && i + 1 < lines.Length && TableSeparatorRegex().IsMatch(lines[i + 1].Trim()))
            {
                var headerCells = SplitTableRow(line);
                i += 2;
                var bodyRows = new List<string[]>();
                while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && lines[i].Contains('|'))
                {
                    bodyRows.Add(SplitTableRow(lines[i]));
                    i++;
                }
                doc.Blocks.Add(BuildTable(headerCells, bodyRows));
                continue;
            }

            // Blockquote
            if (trimmed.StartsWith('>'))
            {
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    var q = lines[i].TrimStart();
                    quoteLines.Add(q.Length > 1 && q[1] == ' ' ? q[2..] : q[1..]);
                    i++;
                }
                var p = new Paragraph
                {
                    BorderBrush = QuoteBorder,
                    BorderThickness = new Thickness(2, 0, 0, 0),
                    Padding = new Thickness(8, 2, 0, 2),
                    Margin = new Thickness(0, 2, 0, 4)
                };
                AddInlines(p.Inlines, string.Join("\n", quoteLines));
                doc.Blocks.Add(p);
                continue;
            }

            // Unordered list
            if (BulletRegex().IsMatch(line))
            {
                var list = new List { MarkerStyle = TextMarkerStyle.Disc, Padding = new Thickness(18, 0, 0, 0), Margin = new Thickness(0, 2, 0, 4) };
                while (i < lines.Length && BulletRegex().Match(lines[i]) is { Success: true } m)
                {
                    var p = new Paragraph { Margin = new Thickness(0, 1, 0, 1) };
                    AddInlines(p.Inlines, m.Groups[2].Value);
                    list.ListItems.Add(new ListItem(p));
                    i++;
                }
                doc.Blocks.Add(list);
                continue;
            }

            // Ordered list
            if (OrderedRegex().IsMatch(line))
            {
                var list = new List { MarkerStyle = TextMarkerStyle.Decimal, Padding = new Thickness(20, 0, 0, 0), Margin = new Thickness(0, 2, 0, 4) };
                while (i < lines.Length && OrderedRegex().Match(lines[i]) is { Success: true } m)
                {
                    var p = new Paragraph { Margin = new Thickness(0, 1, 0, 1) };
                    AddInlines(p.Inlines, m.Groups[2].Value);
                    list.ListItems.Add(new ListItem(p));
                    i++;
                }
                doc.Blocks.Add(list);
                continue;
            }

            // Normal paragraph
            var paraLines = new List<string>();
            while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && !IsBlockStart(lines, i))
            {
                paraLines.Add(lines[i]);
                i++;
            }
            var para = new Paragraph { Margin = new Thickness(0, 1, 0, 4) };
            for (int k = 0; k < paraLines.Count; k++)
            {
                if (k > 0) para.Inlines.Add(new LineBreak());
                AddInlines(para.Inlines, paraLines[k]);
            }
            doc.Blocks.Add(para);
        }

        if (doc.Blocks.Count == 0)
            doc.Blocks.Add(new Paragraph(new Run(markdown)) { Margin = new Thickness(0) });

        return doc;
    }

    private static bool IsBlockStart(string[] lines, int index)
    {
        var line = lines[index];
        var trimmed = line.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal)) return true;
        if (trimmed is "---" or "***" or "___") return true;
        if (TryParseHeading(line, out _, out _)) return true;
        if (trimmed.StartsWith('>')) return true;
        if (BulletRegex().IsMatch(line) || OrderedRegex().IsMatch(line)) return true;
        if (line.Contains('|') && index + 1 < lines.Length && TableSeparatorRegex().IsMatch(lines[index + 1].Trim())) return true;
        return false;
    }

    private static bool TryParseHeading(string line, out int level, out string text)
    {
        level = 0;
        text = "";
        var trimmed = line.TrimStart();
        while (level < trimmed.Length && level < 6 && trimmed[level] == '#') level++;
        if (level == 0 || level >= trimmed.Length || trimmed[level] != ' ') return false;
        text = trimmed[(level + 1)..].Trim();
        return true;
    }

    private static string[] SplitTableRow(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
        if (trimmed.EndsWith('|')) trimmed = trimmed[..^1];
        return trimmed.Split('|').Select(c => c.Trim()).ToArray();
    }

    private static Table BuildTable(string[] headers, List<string[]> rows)
    {
        int cols = Math.Max(headers.Length, rows.Count > 0 ? rows.Max(r => r.Length) : 0);
        var table = new Table
        {
            CellSpacing = 0,
            Margin = new Thickness(0, 3, 0, 5),
            BorderBrush = TableBorder,
            BorderThickness = new Thickness(0.5)
        };
        for (int c = 0; c < cols; c++) table.Columns.Add(new TableColumn());

        var group = new TableRowGroup();
        var headerRow = new TableRow { Background = TableHeaderBackground };
        for (int c = 0; c < cols; c++)
        {
            var p = new Paragraph { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0), FontSize = 11.5 };
            if (c < headers.Length) AddInlines(p.Inlines, headers[c]);
            headerRow.Cells.Add(new TableCell(p)
            {
                BorderBrush = TableBorder,
                BorderThickness = new Thickness(0.5),
                Padding = new Thickness(5, 3, 5, 3)
            });
        }
        group.Rows.Add(headerRow);

        foreach (var row in rows)
        {
            var tr = new TableRow();
            for (int c = 0; c < cols; c++)
            {
                var p = new Paragraph { Margin = new Thickness(0), FontSize = 11.5 };
                if (c < row.Length) AddInlines(p.Inlines, row[c]);
                tr.Cells.Add(new TableCell(p)
                {
                    BorderBrush = TableBorder,
                    BorderThickness = new Thickness(0.5),
                    Padding = new Thickness(5, 2, 5, 2)
                });
            }
            group.Rows.Add(tr);
        }
        table.RowGroups.Add(group);
        return table;
    }

    private static void AddInlines(InlineCollection inlines, string text)
    {
        int pos = 0;
        foreach (Match m in InlineRegex().Matches(text))
        {
            if (m.Index > pos)
                inlines.Add(new Run(text[pos..m.Index]));

            var token = m.Value;
            if (token.StartsWith('`') && token.EndsWith('`') && token.Length >= 2)
            {
                inlines.Add(new Run(token[1..^1])
                {
                    FontFamily = MonoFont,
                    Background = CodeBackground
                });
            }
            else if (token.StartsWith("**", StringComparison.Ordinal) && token.EndsWith("**", StringComparison.Ordinal) && token.Length >= 4)
            {
                inlines.Add(new Bold(new Run(token[2..^2])));
            }
            else if (token.StartsWith("~~", StringComparison.Ordinal) && token.EndsWith("~~", StringComparison.Ordinal) && token.Length >= 4)
            {
                var run = new Run(token[2..^2]) { TextDecorations = TextDecorations.Strikethrough };
                inlines.Add(run);
            }
            else if (token.StartsWith('*') && token.EndsWith('*') && token.Length >= 2)
            {
                inlines.Add(new Italic(new Run(token[1..^1])));
            }
            else if (token.StartsWith('['))
            {
                int closeBracket = token.IndexOf(']');
                var label = closeBracket > 1 ? token[1..closeBracket] : token;
                var url = m.Groups[2].Value;
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    var link = new Hyperlink(new Run(label)) { NavigateUri = uri, Foreground = LinkBrush };
                    link.RequestNavigate += (_, e) =>
                    {
                        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
                        catch { }
                        e.Handled = true;
                    };
                    inlines.Add(link);
                }
                else
                {
                    inlines.Add(new Run(label));
                }
            }
            else
            {
                inlines.Add(new Run(token));
            }

            pos = m.Index + m.Length;
        }

        if (pos < text.Length)
            inlines.Add(new Run(text[pos..]));
    }
}
