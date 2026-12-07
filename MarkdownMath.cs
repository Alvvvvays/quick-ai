using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace QuickAI
{
    internal static class MarkdownMath
    {
        internal const int MaxExpressionLength = 2048;
        private const int MaxDepth = 16, MaxParts = 350;
        private static readonly FontFamily MathFont = new FontFamily("Cambria Math, Microsoft YaHei UI, Segoe UI");
        private static readonly Dictionary<string, string> Symbols = new Dictionary<string, string>(StringComparer.Ordinal) {
            { "times", " × " }, { "cdot", " · " }, { "div", " ÷ " },
            { "approx", " ≈ " }, { "simeq", " ≃ " }, { "sim", " ∼ " }, { "equiv", " ≡ " },
            { "ne", " ≠ " }, { "neq", " ≠ " }, { "le", " ≤ " }, { "leq", " ≤ " },
            { "ge", " ≥ " }, { "geq", " ≥ " }, { "ll", " ≪ " }, { "gg", " ≫ " },
            { "pm", " ± " }, { "mp", " ∓ " }, { "to", " → " }, { "rightarrow", " → " },
            { "leftarrow", " ← " }, { "Rightarrow", " ⇒ " }, { "leftrightarrow", " ↔ " },
            { "propto", " ∝ " }, { "in", " ∈ " }, { "notin", " ∉ " },
            { "alpha", "α" }, { "beta", "β" }, { "gamma", "γ" }, { "delta", "δ" },
            { "epsilon", "ε" }, { "varepsilon", "ϵ" }, { "zeta", "ζ" }, { "eta", "η" },
            { "theta", "θ" }, { "vartheta", "ϑ" }, { "iota", "ι" }, { "kappa", "κ" },
            { "lambda", "λ" }, { "mu", "μ" }, { "nu", "ν" }, { "xi", "ξ" },
            { "pi", "π" }, { "rho", "ρ" }, { "sigma", "σ" }, { "tau", "τ" }, { "upsilon", "υ" },
            { "phi", "ϕ" }, { "varphi", "φ" }, { "chi", "χ" }, { "psi", "ψ" }, { "omega", "ω" },
            { "Gamma", "Γ" }, { "Delta", "Δ" }, { "Theta", "Θ" }, { "Lambda", "Λ" }, { "Xi", "Ξ" },
            { "Pi", "Π" }, { "Sigma", "Σ" }, { "Phi", "Φ" }, { "Psi", "Ψ" }, { "Omega", "Ω" },
            { "infty", "∞" }, { "partial", "∂" }, { "nabla", "∇" }, { "sum", "∑" },
            { "prod", "∏" }, { "int", "∫" }, { "oint", "∮" }, { "circ", "°" },
            { "degree", "°" }, { "prime", "′" }, { "ell", "ℓ" }, { "bullet", "•" },
            { "ldots", "…" }, { "cdots", "⋯" }, { "dots", "…" }, { "ldotp", "." },
            { "langle", "⟨" }, { "rangle", "⟩" }, { "lbrace", "{" }, { "rbrace", "}" },
            { "lvert", "|" }, { "rvert", "|" }, { "vert", "|" }, { "Vert", "‖" },
            { "lfloor", "⌊" }, { "rfloor", "⌋" }, { "lceil", "⌈" }, { "rceil", "⌉" },
            { "sin", "sin " }, { "cos", "cos " }, { "tan", "tan " }, { "log", "log " },
            { "ln", "ln " }, { "exp", "exp " }, { "min", "min " }, { "max", "max " }, { "lim", "lim " },
            { "quad", " " }, { "qquad", " " }, { "enspace", " " }, { "thinspace", " " }, { "negthinspace", "" },
            { "displaystyle", "" }, { "textstyle", "" }, { "limits", "" }, { "nolimits", "" }
        };

        internal static bool TryRender(string expression, bool display, out Inline inline)
        {
            inline = null;
            if (String.IsNullOrWhiteSpace(expression) || expression.Length > MaxExpressionLength) return false;
            try
            {
                var parser = new Parser(expression.Trim(), display);
                inline = parser.Read();
                return true;
            }
            catch (FormatException) { return false; }
        }

        private sealed class Parser
        {
            private readonly string text;
            private readonly bool display;
            private readonly bool aligned;
            private int position, parts, lineBreaks;

            internal Parser(string expression, bool display)
            {
                this.display = display;
                text = expression;
                foreach (string name in new[] { "aligned", "aligned*", "align", "align*", "gathered" })
                {
                    string begin = "\\begin{" + name + "}", end = "\\end{" + name + "}";
                    if (!display || !expression.StartsWith(begin, StringComparison.Ordinal) ||
                        !expression.EndsWith(end, StringComparison.Ordinal)) continue;
                    aligned = true;
                    text = expression.Substring(begin.Length, expression.Length - begin.Length - end.Length).Trim();
                    break;
                }
            }

            internal Inline Read()
            {
                var span = new Span { FontFamily = MathFont };
                ReadSequence(span.Inlines, '\0', 0, display ? 16 : 15);
                if (span.Inlines.FirstInline == null) throw new FormatException();
                return span;
            }

            private void ReadSequence(InlineCollection target, char terminator, int depth, double size)
            {
                if (depth > MaxDepth) throw new FormatException();
                var content = new StringBuilder();
                while (position < text.Length && text[position] != terminator)
                {
                    char ch = text[position];
                    if (ch == '\\' || ch == '{' || ch == '^' || ch == '_')
                    {
                        var atom = ReadAtom(depth, size);
                        var run = atom as Run;
                        if (run != null) content.Append(run.Text);
                        else
                        {
                            AppendText(target, content);
                            target.Add(atom);
                        }
                    }
                    else
                    {
                        if (ch == '}') throw new FormatException();
                        position++;
                        if (ch == '&' && aligned) continue;
                        content.Append(ch == '-' ? '−' : Char.IsWhiteSpace(ch) ? ' ' : ch);
                        if (Char.IsWhiteSpace(ch)) SkipWhitespace();
                    }
                }
                AppendText(target, content);
                if (terminator == '\0') return;
                if (position == text.Length) throw new FormatException();
                position++;
            }

            private Inline ReadAtom(int depth, double size)
            {
                if (depth > MaxDepth || ++parts > MaxParts || position >= text.Length) throw new FormatException();
                char ch = text[position++];
                if (ch == '{') return ReadGroup('}', depth, size);
                if (ch == '}' || ch == '&') throw new FormatException();
                if (ch == '^' || ch == '_')
                {
                    SkipWhitespace();
                    var script = new Span(ReadAtom(depth + 1, Math.Max(8, size * 0.8))) {
                        BaselineAlignment = ch == '^' ? BaselineAlignment.Superscript : BaselineAlignment.Subscript
                    };
                    return script;
                }
                if (ch != '\\') return new Run(ch == '-' ? "−" : ch.ToString());
                return ReadCommand(depth, size);
            }

            private Inline ReadCommand(int depth, double size)
            {
                if (position == text.Length) throw new FormatException();
                if (!AsciiLetter(text[position]))
                {
                    char ch = text[position++];
                    if (ch == '\\' && display && ++lineBreaks <= 12) return new LineBreak();
                    if (ch == '!' || ch == ',' || ch == ';' || ch == ':' || ch == '|')
                        return new Run(ch == '!' ? "" : ch == '|' ? "‖" : " ");
                    if ("{}%$#_&[] ".IndexOf(ch) >= 0) return new Run(ch == ' ' ? "\u00a0" : ch.ToString());
                    throw new FormatException();
                }
                int start = position++;
                while (position < text.Length && AsciiLetter(text[position])) position++;
                string name = text.Substring(start, position - start);
                SkipWhitespace();
                string symbol;
                if (Symbols.TryGetValue(name, out symbol)) return new Run(symbol);
                switch (name)
                {
                    case "frac":
                    case "dfrac":
                    case "tfrac":
                        double small = Math.Max(8, size * (display ? 0.86 : 0.79));
                        var numerator = Argument(depth, small);
                        var denominator = Argument(depth, small);
                        return Fraction(numerator, denominator, small, text.Substring(start - 1, position - start + 1));
                    case "sqrt":
                        Inline index = null;
                        if (position < text.Length && text[position] == '[')
                        {
                            position++;
                            index = ReadGroup(']', depth, 8);
                        }
                        return Root(Argument(depth, size), index, size, text.Substring(start - 1, position - start + 1));
                    case "text":
                    case "mbox":
                    case "operatorname":
                        return new Run(ReadLiteral());
                    case "mathrm":
                    case "mathit":
                    case "mathbf":
                    case "boldsymbol":
                        var styled = new Span(Argument(depth, size));
                        if (name == "mathit") styled.FontStyle = FontStyles.Italic;
                        if (name == "mathbf" || name == "boldsymbol") styled.FontWeight = FontWeights.Bold;
                        return styled;
                    case "left":
                    case "right":
                    case "big":
                    case "Big":
                    case "bigl":
                    case "bigr":
                    case "Bigl":
                    case "Bigr":
                        if (position == text.Length) throw new FormatException();
                        if (text[position] == '.') { position++; return new Run(""); }
                        return ReadAtom(depth + 1, size);
                    case "overline":
                    case "underline":
                        return new Span(Argument(depth, size)) {
                            TextDecorations = name == "overline" ? TextDecorations.OverLine : TextDecorations.Underline
                        };
                    default: throw new FormatException();
                }
            }

            private Inline Argument(int depth, double size)
            {
                SkipWhitespace();
                return ReadAtom(depth + 1, size);
            }

            private Span ReadGroup(char end, int depth, double size)
            {
                var group = new Span();
                ReadSequence(group.Inlines, end, depth + 1, size);
                return group;
            }

            private string ReadLiteral()
            {
                if (position >= text.Length || text[position++] != '{') throw new FormatException();
                var result = new StringBuilder();
                int braces = 1;
                while (position < text.Length)
                {
                    char ch = text[position++];
                    if (ch == '}') { if (--braces == 0) return result.ToString(); }
                    else if (ch == '{') braces++;
                    else if (ch == '\\' && position < text.Length && @"{}%$#_&\".IndexOf(text[position]) >= 0)
                        ch = text[position++];
                    result.Append(Char.IsWhiteSpace(ch) ? ' ' : ch);
                }
                throw new FormatException();
            }

            private void SkipWhitespace()
            {
                while (position < text.Length && Char.IsWhiteSpace(text[position])) position++;
            }

            private static bool AsciiLetter(char ch)
            {
                return (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z');
            }

            private static void AppendText(InlineCollection target, StringBuilder text)
            {
                if (text.Length == 0) return;
                target.Add(new Run(text.ToString()));
                text.Clear();
            }
        }

        private static TextBlock MathLabel(Inline content, double size)
        {
            var label = new TextBlock { FontFamily = MathFont, FontSize = size, TextAlignment = TextAlignment.Center };
            label.Inlines.Add(content);
            return label;
        }

        private static Inline Fraction(Inline numerator, Inline denominator, double size, string source)
        {
            var grid = new Grid { Margin = new Thickness(2, 1, 2, 1) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var lower = new Border { BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Brushes.DimGray,
                Padding = new Thickness(3, 0, 3, 0), Child = MathLabel(denominator, size) };
            Grid.SetRow(lower, 1);
            grid.Children.Add(MathLabel(numerator, size));
            grid.Children.Add(lower);
            AutomationProperties.SetName(grid, source);
            return new InlineUIContainer(grid) { BaselineAlignment = BaselineAlignment.Center };
        }

        private static Inline Root(Inline radical, Inline index, double size, string source)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            if (index != null) panel.Children.Add(MathLabel(index, Math.Max(8, size * .6)));
            panel.Children.Add(MathLabel(new Run("√"), size + 2));
            panel.Children.Add(new Border { BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Brushes.DimGray,
                Padding = new Thickness(1, 0, 2, 0), Child = MathLabel(radical, size) });
            AutomationProperties.SetName(panel, source);
            return new InlineUIContainer(panel) { BaselineAlignment = BaselineAlignment.Center };
        }
    }
}
