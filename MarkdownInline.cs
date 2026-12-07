using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace QuickAI
{
    internal static class MarkdownInline
    {
        private const int MaxNesting = 24;
        private const int MaxTokens = 4096;
        private static readonly SolidColorBrush CodeBackground = ColorBrush(235, 238, 231);
        private static readonly SolidColorBrush LinkColor = ColorBrush(46, 101, 77);
        private static readonly FontFamily CodeFont = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");

        internal static void Add(InlineCollection target, string text)
        {
            if (target == null) throw new ArgumentNullException("target");
            if (String.IsNullOrEmpty(text)) return;
            new Parser(text).Render(target, 0, text.Length, true);
        }

        private static SolidColorBrush ColorBrush(byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
            brush.Freeze();
            return brush;
        }

        // Keep moderately oversized formulas intact as literal tokens when the renderer
        // declines them, while still bounding lookahead on incomplete delimiters.
        internal const int MaxMathLength = MarkdownMath.MaxExpressionLength * 2;

        internal enum MathFence { None, Parentheses, Brackets, Dollar, DoubleDollar }

        // A nonnegative result is the closing position, -1 means more text may complete
        // the formula, and -2 means that a new opener or other markup interrupted it.
        internal static int ClosingMath(string s, int from, int end, MathFence fence)
        {
            for (int i = from; i < end; i++)
            {
                char ch = s[i];
                if (ch == '\\' && i + 1 < end)
                {
                    char next = s[++i];
                    if ((fence == MathFence.Parentheses && next == ')') || (fence == MathFence.Brackets && next == ']')) return i - 1;
                    if ((fence == MathFence.Parentheses && next == '(') || (fence == MathFence.Brackets && next == '[')) return -2;
                }
                else if (ch == '$' && (fence == MathFence.Dollar || fence == MathFence.DoubleDollar))
                {
                    int run = 1;
                    while (i + run < end && s[i + run] == '$') run++;
                    if (run != (fence == MathFence.Dollar ? 1 : 2)) return -2;
                    if (fence == MathFence.Dollar && (i == from || Char.IsWhiteSpace(s[i - 1]) ||
                        (i + 1 < end && Char.IsDigit(s[i + 1])))) return -2;
                    return i;
                }
                else if (ch == '\u0060') return -2;
            }
            return -1;
        }

        internal static bool MathAt(string s, int at, int end, out int width, out int after, out bool display)
        {
            width = after = 0;
            display = false;
            MathFence fence;
            if (s[at] == '\\' && at + 1 < end && (s[at + 1] == '(' || s[at + 1] == '['))
            {
                fence = s[at + 1] == '(' ? MathFence.Parentheses : MathFence.Brackets;
                width = 2;
            }
            else if (s[at] == '$')
            {
                width = at + 1 < end && s[at + 1] == '$' ? 2 : 1;
                if (at + width >= end || s[at + width] == '$' || (at > 0 && s[at - 1] == '$')) return false;
                if (width == 1 && (Char.IsWhiteSpace(s[at + 1]) || (at > 0 && Char.IsDigit(s[at - 1])))) return false;
                fence = width == 2 ? MathFence.DoubleDollar : MathFence.Dollar;
            }
            else return false;
            int from = at + width;
            int limit = from + Math.Min(end - from, MaxMathLength + width);
            int close = ClosingMath(s, from, limit, fence);
            if (close <= from) return false;
            after = close + width;
            if (fence == MathFence.Dollar && Char.IsDigit(s[from]) && after < end &&
                (Char.IsLetter(s[after]) || s[after] == '\\') && PriceFollowedByProse(s, from, close))
                return false;
            display = fence == MathFence.Brackets || fence == MathFence.DoubleDollar;
            return true;
        }

        private static bool PriceFollowedByProse(string s, int from, int close)
        {
            // A price and the next formula can touch Chinese prose without whitespace:
            // "$10，公式是$x^2$". Leave the first dollar alone so the second opens the formula.
            int i = from;
            while (i < close && (Char.IsDigit(s[i]) || s[i] == '.' || s[i] == ',')) i++;
            int numberEnd = i;
            while (i < close && Char.IsWhiteSpace(s[i])) i++;
            if (i == close) return false;
            return (Char.IsLetter(s[i]) && (i > numberEnd || s[i] >= '\u3000')) ||
                (Char.IsPunctuation(s[i]) && s[i] >= '\u3000');
        }

        private enum Kind { Literal, Escape, Code, Open, Close, Link, Math }

        private sealed class Token
        {
            internal int Start, Length, Fence, LabelEnd;
            internal Kind Type;
            internal Uri Address;
            internal bool Display;
            internal Token(int start, int length, Kind type)
            {
                Start = start;
                Length = length;
                Type = type;
            }
        }

        private sealed class Parser
        {
            private readonly string text;
            // Index code runs and balanced brackets once; looking up a missing closing
            // delimiter while the answer is still streaming must not rescan the remaining text.
            private readonly Dictionary<int, int> codeEnds = new Dictionary<int, int>();
            private readonly Dictionary<int, int> brackets = new Dictionary<int, int>();

            internal Parser(string text)
            {
                this.text = text;
                if (text.IndexOf('`') >= 0)
                {
                    var next = new Dictionary<int, int>();
                    for (int i = text.Length - 1; i >= 0; i--)
                    {
                        if (text[i] != '`') continue;
                        int end = i + 1;
                        while (i > 0 && text[i - 1] == '`') i--;
                        int length = end - i, closing;
                        if (next.TryGetValue(length, out closing)) codeEnds[i] = closing;
                        next[length] = i;
                    }
                }
                if (text.IndexOf('[') >= 0) IndexBrackets();
            }

            private void IndexBrackets()
            {
                var square = new Stack<int>();
                var round = new Stack<int>();
                for (int i = 0; i < text.Length; i++)
                {
                    char ch = text[i];
                    int width, after;
                    bool display;
                    if (square.Count > 0 && (ch == '\\' || ch == '$') &&
                        MathAt(text, i, text.Length, out width, out after, out display))
                    {
                        i = after - 1;
                        continue;
                    }
                    if (ch == '\\' && i + 1 < text.Length && Escapable(text[i + 1])) { i++; continue; }
                    if (ch == '`')
                    {
                        int length = Count(i, text.Length, ch), closing;
                        i = codeEnds.TryGetValue(i, out closing) ? closing + length - 1 : i + length - 1;
                    }
                    else if (ch == '[') square.Push(i);
                    else if (ch == '(') round.Push(i);
                    else if (ch == ']' && square.Count > 0) brackets[square.Pop()] = i;
                    else if (ch == ')' && round.Count > 0) brackets[round.Pop()] = i;
                }
            }

            internal void Render(InlineCollection target, int start, int end, bool allowLinks)
            {
                var tokens = Scan(start, end, allowLinks);
                var parents = new Stack<InlineCollection>();
                var plain = new StringBuilder();
                int position = start;
                foreach (var token in tokens)
                {
                    plain.Append(text, position, token.Start - position);
                    position = token.Start + token.Length;
                    if (token.Type == Kind.Literal) { plain.Append(text, token.Start, token.Length); continue; }
                    if (token.Type == Kind.Escape) { plain.Append(text[token.Start + 1]); continue; }
                    FlushTo(target, plain);
                    if (token.Type == Kind.Open)
                    {
                        Span span;
                        if (text[token.Start] == '~') span = new Span { TextDecorations = TextDecorations.Strikethrough };
                        else span = token.Length == 2 ? (Span)new Bold() : new Italic();
                        target.Add(span);
                        parents.Push(target);
                        target = span.Inlines;
                    }
                    else if (token.Type == Kind.Close) target = parents.Pop();
                    else if (token.Type == Kind.Math)
                    {
                        Inline math;
                        string expression = text.Substring(token.Start + token.Fence, token.Length - 2 * token.Fence);
                        if (MarkdownMath.TryRender(expression, token.Display, out math)) target.Add(math);
                        else target.Add(new Run(text.Substring(token.Start, token.Length)));
                    }
                    else if (token.Type == Kind.Code)
                    {
                        string code = text.Substring(token.Start + token.Fence, token.Length - 2 * token.Fence)
                            .Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
                        if (code.Length > 1 && code[0] == ' ' && code[code.Length - 1] == ' ' && code.Trim(' ').Length > 0)
                            code = code.Substring(1, code.Length - 2);
                        target.Add(new Run(code) { FontFamily = CodeFont, Background = CodeBackground });
                    }
                    else if (token.Type == Kind.Link)
                    {
                        var link = new Hyperlink { NavigateUri = token.Address, ToolTip = token.Address.AbsoluteUri, Foreground = LinkColor };
                        link.Click += OpenLink;
                        if (token.LabelEnd == token.Start + 1) link.Inlines.Add(new Run(token.Address.AbsoluteUri));
                        else Render(link.Inlines, token.Start + 1, token.LabelEnd, false);
                        target.Add(link);
                    }
                }
                plain.Append(text, position, end - position);
                FlushTo(target, plain);
            }

            private List<Token> Scan(int start, int end, bool allowLinks)
            {
                var tokens = new List<Token>();
                var open = new List<Token>();
                for (int i = start; i < end && tokens.Count < MaxTokens;)
                {
                    char ch = text[i];
                    int width, after;
                    bool display;
                    if ((ch == '\\' || ch == '$') && MathAt(text, i, end, out width, out after, out display))
                    {
                        tokens.Add(new Token(i, after - i, Kind.Math) { Fence = width, Display = display });
                        i = after;
                    }
                    else if (ch == '\\' && i + 1 < end && Escapable(text[i + 1]))
                    {
                        tokens.Add(new Token(i, 2, Kind.Escape));
                        i += 2;
                    }
                    else if (ch == '`')
                    {
                        int fence = Count(i, end, ch), closing;
                        if (codeEnds.TryGetValue(i, out closing) && closing + fence <= end)
                        {
                            int length = closing + fence - i;
                            tokens.Add(new Token(i, length, Kind.Code) { Fence = fence });
                            i += length;
                        }
                        else i += fence;
                    }
                    else if (allowLinks && ch == '[')
                    {
                        var link = LinkAt(i, end);
                        if (link == null) i++;
                        else { tokens.Add(link); i += link.Length; }
                    }
                    else if (ch == '*' || ch == '_' || ch == '~')
                    {
                        int length = Count(i, end, ch);
                        if ((ch == '~' && length == 2) || (ch != '~' && length <= 3))
                            Delimiters(tokens, open, i, length, start, end);
                        i += length;
                    }
                    else i++;
                }
                return tokens;
            }

            private void Delimiters(List<Token> tokens, List<Token> open, int start, int length, int left, int right)
            {
                char marker = text[start];
                int after = start + length;
                char prev = start == left ? ' ' : text[start - 1];
                char next = after == right ? ' ' : text[after];
                // Preserve ASCII identifiers such as pump_inlet_tag. CJK text commonly has
                // no surrounding spaces, so Latin word-boundary rules would hide valid markup.
                if (marker == '_' && AsciiWord(prev) && AsciiWord(next)) return;
                bool canClose = start > left && !Char.IsWhiteSpace(prev);
                if (!canClose && length == 2 && marker != '~' &&
                    (Char.IsWhiteSpace(next) || Char.IsPunctuation(next)))
                {
                    int pos = start - 1;
                    while (pos >= left && (text[pos] == ' ' || text[pos] == '\t' || text[pos] == '\u3000')) pos--;
                    if (pos >= left && Char.IsPunctuation(text[pos])) canClose = true;
                }
                int at = start;
                while (canClose && at < after)
                {
                    int index = open.Count - 1;
                    while (index >= 0 && (text[open[index].Start] != marker || open[index].Length > after - at)) index--;
                    if (index < 0) break;
                    var opening = open[index];
                    opening.Type = Kind.Open;
                    open.RemoveRange(index, open.Count - index);
                    tokens.Add(new Token(at, opening.Length, Kind.Close));
                    at += opening.Length;
                }
                if (Char.IsWhiteSpace(next)) return;
                while (at < after && open.Count < MaxNesting)
                {
                    int size = Math.Min(2, after - at);
                    var token = new Token(at, size, Kind.Literal);
                    open.Add(token);
                    tokens.Add(token);
                    at += size;
                }
            }

            private Token LinkAt(int at, int end)
            {
                int labelEnd, destinationEnd;
                if (!brackets.TryGetValue(at, out labelEnd) || labelEnd + 1 >= end || text[labelEnd + 1] != '(' ||
                    !brackets.TryGetValue(labelEnd + 1, out destinationEnd) || destinationEnd >= end) return null;
                int from = labelEnd + 2, length = destinationEnd - from;
                if (length <= 0 || length > 8192) return null;
                if (text[from] == '<' && text[destinationEnd - 1] == '>' && length > 2) { from++; length -= 2; }
                string address = text.Substring(from, length);
                foreach (char c in address) if (Char.IsWhiteSpace(c) || Char.IsControl(c)) return null;
                Uri uri;
                if (!Uri.TryCreate(address, UriKind.Absolute, out uri) || String.IsNullOrEmpty(uri.Host) ||
                    (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return null;
                return new Token(at, destinationEnd - at + 1, Kind.Link) { LabelEnd = labelEnd, Address = uri };
            }

            private int Count(int at, int end, char ch)
            {
                int pos = at + 1;
                while (pos < end && text[pos] == ch) pos++;
                return pos - at;
            }
        }

        private static void FlushTo(InlineCollection target, StringBuilder plain)
        {
            if (plain.Length == 0) return;
            target.Add(new Run(plain.ToString()));
            plain.Clear();
        }

        private static void OpenLink(object sender, RoutedEventArgs args)
        {
            var link = (Hyperlink)sender;
            args.Handled = true;
            try { Process.Start(new ProcessStartInfo(link.NavigateUri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Win32Exception) { link.ToolTip = "无法打开浏览器。链接地址为 " + link.NavigateUri.AbsoluteUri; }
            catch (InvalidOperationException) { link.ToolTip = link.NavigateUri.AbsoluteUri; }
        }

        private static bool Escapable(char c)
        {
            return (c >= '!' && c <= '/') || (c >= ':' && c <= '@') ||
                (c >= '[' && c <= '`') || (c >= '{' && c <= '~');
        }

        private static bool AsciiWord(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
        }
    }
}
