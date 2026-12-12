using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace QuickAI
{
    internal static class MarkdownBlocks
    {
        private static readonly Brush Rule = ColorBrush(204, 219, 210);
        private static readonly Brush Header = ColorBrush(226, 239, 231);
        private static readonly Brush Stripe = ColorBrush(242, 247, 243);
        private static readonly Brush CodeBackground = ColorBrush(236, 242, 238);
        private static readonly Brush QuoteRule = ColorBrush(131, 156, 134);
        private static readonly FontFamily CodeFont = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");
        private const int MaxTableColumns = 24;
        private const int MaxNativeTableCells = 2048;

        private static Brush ColorBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        internal static void Render(FlowDocument doc, string source)
        {
            doc.Blocks.Clear();
            Append(doc.Blocks, source);
        }

        internal static void Append(BlockCollection target, string source)
        {
            if (String.IsNullOrEmpty(source)) return;
            Write(target, source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'), 0);
        }

        private static void Write(BlockCollection blocks, IList<string> lines, int depth)
        {
            if (depth >= 8)
            {
                blocks.Add(new Paragraph(new Run(String.Join("\n", lines))));
                return;
            }
            for (int i = 0; i < lines.Count; )
            {
                string line = lines[i];
                if (String.IsNullOrWhiteSpace(line)) { i++; continue; }
                char marker;
                int length, level, textAt;
                List<string> cells;
                TextAlignment[] alignment;
                ListMarker list;
                if (TryFence(line, out marker, out length))
                {
                    WriteCode(blocks, lines, ref i, marker, length);
                }
                else if (WriteDisplay(blocks, lines, ref i)) continue;
                else if (Heading(line, out level, out textAt))
                {
                    WriteHeading(blocks, level, HeadingText(line.Substring(textAt)));
                    i++;
                }
                else if (QuoteStart(line) >= 0)
                {
                    var inside = new List<string>();
                    while (i < lines.Count && (textAt = QuoteStart(lines[i])) >= 0)
                        inside.Add(lines[i++].Substring(textAt));
                    var quote = new Section { BorderBrush = QuoteRule, BorderThickness = new Thickness(3,0,0,0),
                        Padding = new Thickness(10,2,1,0), Margin = new Thickness(0,3,0,6) };
                    Write(quote.Blocks, inside, depth + 1);
                    blocks.Add(quote);
                }
                else if (Thematic(line))
                {
                    blocks.Add(new Paragraph { BorderBrush = Rule, BorderThickness = new Thickness(0,0,0,1),
                        FontSize = 1, LineHeight = 1, Margin = new Thickness(0,5,0,8) });
                    i++;
                }
                else if (ReadListMarker(line, out list))
                {
                    WriteList(blocks, lines, ref i, list, depth);
                }
                else if (TableHeader(lines, i, out cells, out alignment))
                {
                    WriteTable(blocks, lines, ref i, cells, alignment);
                }
                else if (i + 1 < lines.Count && (level = Underline(lines[i + 1])) > 0)
                {
                    WriteHeading(blocks, level, line.Trim());
                    i += 2;
                }
                else
                {
                    WriteParagraph(blocks, lines, ref i);
                }
            }
        }

        private static int Indent(string s)
        {
            int i = 0;
            while (i < s.Length && s[i] == ' ') i++;
            return i;
        }

        internal static MarkdownInline.MathFence DisplayOpening(string line, out int from)
        {
            int at = Indent(line);
            from = at + 2;
            if (at > 3 || from > line.Length) return MarkdownInline.MathFence.None;
            MarkdownInline.MathFence fence;
            if (line[at] == '\\' && line[at + 1] == '[') fence = MarkdownInline.MathFence.Brackets;
            else if (line[at] == '$' && line[at + 1] == '$' && (from == line.Length || line[from] != '$'))
                fence = MarkdownInline.MathFence.DoubleDollar;
            else return MarkdownInline.MathFence.None;
            int close = MarkdownInline.ClosingMath(line, from, from + Math.Min(line.Length - from, MarkdownInline.MaxMathLength + 2), fence);
            if (close >= 0)
                for (int i = close + 2; i < line.Length; i++)
                    if (!Char.IsWhiteSpace(line[i])) return MarkdownInline.MathFence.None;
            return close == -2 ? MarkdownInline.MathFence.None : fence;
        }

        private static bool WriteDisplay(BlockCollection blocks, IList<string> lines, ref int index)
        {
            int from;
            var fence = DisplayOpening(lines[index], out from);
            if (fence == MarkdownInline.MathFence.None) return false;
            int start = from - 2;
            var expression = new StringBuilder();
            for (int row = index; row < lines.Count; row++, from = 0)
            {
                string line = lines[row];
                char codeFence;
                int fenceLength;
                if (row != index && TryFence(line, out codeFence, out fenceLength)) return false;
                int remaining = MarkdownInline.MaxMathLength - expression.Length;
                if (remaining < 0) return false;
                int limit = from + Math.Min(line.Length - from, remaining + 2);
                int close = MarkdownInline.ClosingMath(line, from, limit, fence);
                if (close >= 0)
                {
                    for (int i = close + 2; i < line.Length; i++)
                        if (!Char.IsWhiteSpace(line[i])) return false;
                    expression.Append(line, from, close - from);
                    Inline inline;
                    if (!MarkdownMath.TryRender(expression.ToString(), true, out inline))
                        inline = new Run(lines[index].Substring(start, 2) + expression + line.Substring(close, 2));
                    blocks.Add(new Paragraph(inline) { TextAlignment = TextAlignment.Center, Margin = new Thickness(0,4,0,8) });
                    index = row + 1;
                    return true;
                }
                if (close == -2 || limit < line.Length) return false;
                expression.Append(line, from, line.Length - from).Append('\n');
            }
            return false;
        }

        internal static bool TryFence(string line, out char marker, out int length)
        {
            int start = Indent(line);
            marker = start < line.Length ? line[start] : '\0';
            length = 0;
            if (start > 3 || (marker != '`' && marker != '~')) return false;
            while (start + length < line.Length && line[start + length] == marker) length++;
            return length >= 3 && (marker != '`' || line.IndexOf('`', start + length) < 0);
        }

        internal static bool ClosesFence(string line, char marker, int length)
        {
            int start = Indent(line), i = start;
            if (start > 3) return false;
            while (i < line.Length && line[i] == marker) i++;
            if (i - start < length) return false;
            while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
            return i == line.Length;
        }

        private static void WriteCode(BlockCollection blocks, IList<string> lines, ref int i, char marker, int length)
        {
            int indent = Indent(lines[i++]);
            var content = new List<string>();
            while (i < lines.Count && !ClosesFence(lines[i], marker, length))
            {
                string part = lines[i++];
                content.Add(part.Substring(Math.Min(indent, Indent(part))));
            }
            if (i < lines.Count) i++;
            blocks.Add(new Paragraph(new Run(String.Join("\n", content))) {
                FontFamily = CodeFont, FontSize = 13, Background = CodeBackground, Padding = new Thickness(8,6,8,6),
                BorderBrush = Rule, BorderThickness = new Thickness(1), Margin = new Thickness(0,3,0,7)
            });
        }

        private static int QuoteStart(string line)
        {
            int i = Indent(line);
            if (i > 3 || i == line.Length || line[i] != '>') return -1;
            i++;
            return i < line.Length && (line[i] == ' ' || line[i] == '\t') ? i + 1 : i;
        }

        private static bool Heading(string line, out int level, out int textAt)
        {
            int start = Indent(line);
            textAt = start;
            while (textAt < line.Length && line[textAt] == '#') textAt++;
            level = textAt - start;
            return start <= 3 && level >= 1 && level <= 6 &&
                (textAt == line.Length || Char.IsWhiteSpace(line[textAt]));
        }

        private static string HeadingText(string suffix)
        {
            string s = suffix.TrimEnd();
            int end = s.Length;
            while (end > 0 && s[end - 1] == '#') end--;
            if (end > 0 && end < s.Length && Char.IsWhiteSpace(s[end - 1])) s = s.Substring(0, end);
            return s.Trim();
        }

        private static void WriteHeading(BlockCollection blocks, int level, string value)
        {
            var p = new Paragraph { FontSize = level == 1 ? 21 : level == 2 ? 18 : level == 3 ? 16 : 15,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,5,0,4) };
            MarkdownInline.Add(p.Inlines, value);
            blocks.Add(p);
        }

        private static int Underline(string line)
        {
            if (Indent(line) > 3) return 0;
            string s = line.Trim();
            if (s.Length == 0 || (s[0] != '=' && s[0] != '-')) return 0;
            for (int i = 1; i < s.Length; i++) if (s[i] != s[0]) return 0;
            return s[0] == '=' ? 1 : 2;
        }

        private static bool Thematic(string line)
        {
            int start = Indent(line), count = 0;
            if (start > 3 || start == line.Length) return false;
            char c = line[start];
            if (c != '-' && c != '*' && c != '_') return false;
            for (int i = start; i < line.Length; i++)
                if (line[i] == c) count++;
                else if (line[i] != ' ' && line[i] != '\t') return false;
            return count >= 3;
        }

        private static bool BlockStarts(string line)
        {
            char fence;
            int length, level, at;
            ListMarker list;
            return TryFence(line, out fence, out length) || Heading(line, out level, out at) ||
                QuoteStart(line) >= 0 || Thematic(line) || ReadListMarker(line, out list) ||
                DisplayOpening(line, out at) != MarkdownInline.MathFence.None;
        }

        private static void WriteParagraph(BlockCollection blocks, IList<string> lines, ref int i)
        {
            var p = new Paragraph { Margin = new Thickness(0,0,0,7) };
            var text = new StringBuilder();
            List<string> cells;
            TextAlignment[] alignment;
            while (true)
            {
                string line = lines[i++].TrimStart();
                bool more = i < lines.Count && !String.IsNullOrWhiteSpace(lines[i]) &&
                    !BlockStarts(lines[i]) && !TableHeader(lines, i, out cells, out alignment) &&
                    !(i + 1 < lines.Count && Underline(lines[i + 1]) > 0);
                bool hard = more && line.EndsWith("  ", StringComparison.Ordinal);
                line = line.TrimEnd();
                int end = line.Length;
                while (end > 0 && line[end - 1] == '\\') end--;
                if (more && (line.Length - end) % 2 == 1)
                {
                    hard = true;
                    line = line.Substring(0, line.Length - 1);
                }
                if (text.Length > 0) text.Append(' ');
                text.Append(line);
                if (hard)
                {
                    MarkdownInline.Add(p.Inlines, text.ToString());
                    p.Inlines.Add(new LineBreak());
                    text.Clear();
                }
                if (!more) break;
            }
            if (text.Length > 0) MarkdownInline.Add(p.Inlines, text.ToString());
            blocks.Add(p);
        }

        private struct ListMarker
        {
            internal int Indent, Content, Number;
            internal char Kind;
            internal bool Ordered { get { return Kind == '.' || Kind == ')'; } }
        }

        private static bool ReadListMarker(string line, out ListMarker marker)
        {
            marker = new ListMarker { Indent = Indent(line) };
            int i = marker.Indent;
            if (i > 3 || i == line.Length) return false;
            if (line[i] >= '0' && line[i] <= '9')
            {
                while (i < line.Length && line[i] >= '0' && line[i] <= '9' && i - marker.Indent < 9)
                    marker.Number = marker.Number * 10 + (line[i++] - '0');
                if (i == line.Length || (line[i] != '.' && line[i] != ')')) return false;
            }
            else if (line[i] != '-' && line[i] != '+' && line[i] != '*') return false;
            marker.Kind = line[i++];
            if (i < line.Length && line[i] != ' ' && line[i] != '\t') return false;
            while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
            marker.Content = i;
            return true;
        }

        private static void WriteList(BlockCollection blocks, IList<string> lines, ref int i, ListMarker first, int depth)
        {
            // WPF's automatic marker cannot start at zero, which is valid Markdown.
            bool manualNumbers = first.Ordered && first.Number == 0;
            var list = new System.Windows.Documents.List {
                MarkerStyle = manualNumbers ? TextMarkerStyle.None : first.Ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                StartIndex = Math.Max(1, first.Number), Padding = new Thickness(23,0,0,0), MarkerOffset = 4,
                Margin = new Thickness(0,1,0,5)
            };
            ListMarker marker;
            while (i < lines.Count && ReadListMarker(lines[i], out marker) && !Thematic(lines[i]) &&
                   marker.Indent == first.Indent && marker.Kind == first.Kind)
            {
                var item = new ListItem();
                var inside = new List<string> { lines[i++].Substring(marker.Content) };
                while (i < lines.Count)
                {
                    if (String.IsNullOrWhiteSpace(lines[i]))
                    {
                        int next = i + 1;
                        while (next < lines.Count && String.IsNullOrWhiteSpace(lines[next])) next++;
                        if (next == lines.Count) break;
                        if (Indent(lines[next]) <= first.Indent)
                        {
                            ListMarker sibling;
                            if (ReadListMarker(lines[next], out sibling) && sibling.Indent == first.Indent &&
                                sibling.Kind == first.Kind && !Thematic(lines[next])) i = next;
                            break;
                        }
                        inside.Add("");
                        i = next;
                    }
                    string more = lines[i];
                    int indent = Indent(more);
                    if (indent <= first.Indent && BlockStarts(more)) break;
                    if (indent <= first.Indent && i + 1 < lines.Count && lines[i + 1].IndexOf('|') >= 0)
                    {
                        List<string> cells;
                        TextAlignment[] alignment;
                        if (TableHeader(lines, i, out cells, out alignment)) break;
                    }
                    inside.Add(more.Substring(Math.Min(indent, marker.Content)));
                    i++;
                }
                Write(item.Blocks, inside, depth + 1);
                if (item.Blocks.Count == 0) item.Blocks.Add(new Paragraph());
                if (manualNumbers)
                {
                    var p = item.Blocks.FirstBlock as Paragraph;
                    if (p == null) { p = new Paragraph(); item.Blocks.InsertBefore(item.Blocks.FirstBlock, p); }
                    var number = new Run(list.ListItems.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + ". ");
                    if (p.Inlines.FirstInline == null) p.Inlines.Add(number);
                    else p.Inlines.InsertBefore(p.Inlines.FirstInline, number);
                }
                list.ListItems.Add(item);
            }
            blocks.Add(list);
        }

        private static bool TableHeader(IList<string> lines, int i, out List<string> cells, out TextAlignment[] alignment)
        {
            cells = null;
            alignment = null;
            if (i + 1 >= lines.Count) return false;
            string divider = lines[i + 1];
            if (divider.IndexOf('|') < 0 && lines[i].IndexOf('|') < 0) return false;
            foreach (char c in divider)
                if (c != ' ' && c != '\t' && c != '-' && c != ':' && c != '|') return false;
            bool explicitDivider, explicitHeader;
            var parts = SplitCells(divider, out explicitDivider);
            if (parts.Count > MaxTableColumns) return false;
            alignment = new TextAlignment[parts.Count];
            for (int col = 0; col < parts.Count; col++)
            {
                string value = parts[col];
                bool left = value.StartsWith(":", StringComparison.Ordinal);
                bool right = value.EndsWith(":", StringComparison.Ordinal);
                int start = left ? 1 : 0, end = value.Length - (right ? 1 : 0);
                if (end <= start) return false;
                for (int j = start; j < end; j++) if (value[j] != '-') return false;
                alignment[col] = left && right ? TextAlignment.Center : right ? TextAlignment.Right : TextAlignment.Left;
            }
            cells = SplitCells(lines[i], out explicitHeader);
            return (explicitHeader || explicitDivider) && cells.Count == parts.Count && cells.Count > 0;
        }

        private static List<string> SplitCells(string source, out bool hasSeparator)
        {
            string s = source.Trim();
            var cells = new List<string>();
            var cell = new StringBuilder();
            // Only matched backtick runs protect pipes. Pre-index the last run of each width
            // so a row containing many unmatched backticks is still processed in linear time.
            var lastRun = new Dictionary<int, int>();
            for (int i = s.IndexOf('`'); i >= 0 && i < s.Length; )
            {
                int end = i + 1;
                while (end < s.Length && s[end] == '`') end++;
                lastRun[end - i] = i;
                i = s.IndexOf('`', end);
            }
            int code = 0, lastDivider = -1;
            for (int i = 0; i < s.Length; )
            {
                char c = s[i++];
                int delimiterWidth, after;
                bool display;
                if (code == 0 && (c == '\\' || c == '$') &&
                    MarkdownInline.MathAt(s, i - 1, s.Length, out delimiterWidth, out after, out display))
                {
                    cell.Append(s, i - 1, after - i + 1);
                    i = after;
                }
                else if (c == '\\' && i < s.Length && s[i] == '|') { cell.Append('|'); i++; }
                else if (c == '\\' && code == 0 && i < s.Length && (s[i] == '\\' || s[i] == '`' || s[i] == '$'))
                {
                    cell.Append(c).Append(s[i++]);
                }
                else if (c == '`')
                {
                    int start = i - 1;
                    while (i < s.Length && s[i] == '`') i++;
                    int width = i - start;
                    if (code == width) code = 0;
                    else if (code == 0 && lastRun.ContainsKey(width) && lastRun[width] > start) code = width;
                    cell.Append(s, start, width);
                }
                else if (c == '|' && code == 0)
                {
                    if (i > 1) cells.Add(cell.ToString().Trim());
                    cell.Clear();
                    lastDivider = i - 1;
                }
                else cell.Append(c);
            }
            if (lastDivider != s.Length - 1 || cells.Count == 0) cells.Add(cell.ToString().Trim());
            hasSeparator = lastDivider >= 0;
            return cells;
        }

        private static void WriteTable(BlockCollection blocks, IList<string> lines, ref int i,
            List<string> header, TextAlignment[] alignment)
        {
            var table = new Table { CellSpacing = 0, FontSize = 13.5, LineHeight = 20, Background = Brushes.White,
                Margin = new Thickness(0,4,0,8) };
            for (int col = 0; col < alignment.Length; col++)
                table.Columns.Add(new TableColumn { Width = new GridLength(1, GridUnitType.Star) });
            var group = new TableRowGroup();
            table.RowGroups.Add(group);
            AddRow(group, header, alignment, true);
            i += 2;
            // Cap the number of native WPF cell objects. Keep unusually large responses readable
            // as literal row text once the limit is reached.
            var overflow = new StringBuilder();
            while (i < lines.Count && !String.IsNullOrWhiteSpace(lines[i]) && !BlockStarts(lines[i]))
            {
                string line = lines[i++];
                if (group.Rows.Count >= MaxNativeTableCells / alignment.Length)
                {
                    if (overflow.Length > 0) overflow.Append('\n');
                    overflow.Append(line);
                }
                else
                {
                    bool hasSeparator;
                    AddRow(group, SplitCells(line, out hasSeparator), alignment, false);
                }
            }
            blocks.Add(table);
            if (overflow.Length > 0) blocks.Add(new Paragraph(new Run(overflow.ToString())) { FontFamily = CodeFont, FontSize = 13 });
        }

        private static void AddRow(TableRowGroup group, List<string> fields, TextAlignment[] alignment, bool isHeader)
        {
            var row = new TableRow();
            int index = group.Rows.Count;
            if (isHeader) { row.Background = Header; row.FontWeight = FontWeights.SemiBold; }
            else if (index % 2 == 0) row.Background = Stripe;
            group.Rows.Add(row);
            if (fields.Count > alignment.Length)
            {
                // Preserve overflow cells in a malformed row instead of dropping the text.
                fields[alignment.Length - 1] = String.Join(" | ", fields.GetRange(alignment.Length - 1,
                    fields.Count - alignment.Length + 1));
            }
            double horizontalPadding = alignment.Length > 4 ? 2 : 5;
            for (int col = 0; col < alignment.Length; col++)
            {
                var p = new Paragraph { Margin = new Thickness(0), TextAlignment = alignment[col] };
                if (col < fields.Count) MarkdownInline.Add(p.Inlines, fields[col]);
                row.Cells.Add(new TableCell(p) {
                    BorderBrush = Rule, BorderThickness = new Thickness(col == 0 ? 1 : 0, isHeader ? 1 : 0, 1, 1),
                    Padding = new Thickness(horizontalPadding,4,horizontalPadding,4)
                });
            }
        }
    }
}
