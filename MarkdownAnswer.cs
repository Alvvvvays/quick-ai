using System;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace QuickAI
{
    internal sealed class MarkdownAnswer : RichTextBox
    {
        // Keep the exact model response for copying and follow-up requests.
        private readonly StringBuilder source = new StringBuilder();
        private readonly Section live = new Section { Margin = new Thickness(0) };
        private int committed;
        private int boundary;
        private int lineStart;
        private char fence;
        private int fenceLength;
        private MarkdownInline.MathFence mathFence;
        private int mathStart;

        internal string SourceText { get { return source.ToString(); } }
        internal bool HasText { get { return source.Length != 0; } }

        internal MarkdownAnswer()
        {
            IsReadOnly = true;
            IsReadOnlyCaretVisible = false;
            IsDocumentEnabled = true;
            IsUndoEnabled = false;
            IsTabStop = false;
            Padding = new Thickness(0);
            BorderThickness = new Thickness(0);
            Background = Brushes.Transparent;
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            Document = new FlowDocument(live) {
                FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI, Microsoft JhengHei UI"),
                FontSize = 15, Foreground = new SolidColorBrush(Color.FromRgb(31, 49, 42)),
                LineHeight = 23, LineStackingStrategy = LineStackingStrategy.MaxHeight,
                PagePadding = new Thickness(0), TextAlignment = TextAlignment.Left
            };
        }

        internal void AppendMarkdown(string chunk)
        {
            if (String.IsNullOrEmpty(chunk)) return;
            int oldLength = source.Length;
            source.Append(chunk);
            for (int newline = chunk.IndexOf('\n'); newline >= 0; newline = chunk.IndexOf('\n', newline + 1))
            {
                int end = oldLength + newline;
                int start = lineStart;
                string line = source.ToString(start, end - start).TrimEnd('\r');
                lineStart = end + 1;
                if (fence != '\0')
                {
                    if (MarkdownBlocks.ClosesFence(line, fence, fenceLength)) fence = '\0';
                    continue;
                }
                char marker;
                int length;
                bool code = MarkdownBlocks.TryFence(line, out marker, out length);
                if (mathFence != MarkdownInline.MathFence.None)
                {
                    int close = !code && end - mathStart <= MarkdownInline.MaxMathLength + 2
                        ? MarkdownInline.ClosingMath(line, 0, line.Length, mathFence) : -2;
                    if (close == -1) continue;
                    mathFence = MarkdownInline.MathFence.None;
                    if (close >= 0) continue;
                }
                if (code) { fence = marker; fenceLength = length; }
                else if (String.IsNullOrWhiteSpace(line)) boundary = lineStart;
                else
                {
                    int from;
                    var opening = MarkdownBlocks.DisplayOpening(line, out from);
                    if (opening != MarkdownInline.MathFence.None && line.Length - from <= MarkdownInline.MaxMathLength &&
                        MarkdownInline.ClosingMath(line, from, line.Length, opening) == -1)
                    {
                        mathFence = opening;
                        mathStart = start + from;
                    }
                }
            }

            BeginChange();
            try
            {
                live.Blocks.Clear();
                if (boundary > committed)
                {
                    // Earlier blocks keep their native layout while the last paragraph or table grows.
                    Document.Blocks.Remove(live);
                    AppendBlocks(Document.Blocks, source.ToString(committed, boundary - committed));
                    Document.Blocks.Add(live);
                    committed = boundary;
                }
                AppendBlocks(live.Blocks, source.ToString(committed, source.Length - committed));
            }
            finally { EndChange(); }
        }

        internal string CompleteWithTail(string tail)
        {
            source.Append(tail);
            return Complete();
        }

        internal void Finish() { Complete(); }

        private string Complete()
        {
            if (source.Length == 0) return "";
            string markdown = SourceText;
            // A complete parse resolves constructs that can span a blank line, such as loose lists.
            BeginChange();
            try
            {
                live.Blocks.Clear();
                Document.Blocks.Clear();
                AppendBlocks(Document.Blocks, markdown);
            }
            finally { EndChange(); }
            return markdown;
        }

        private static void AppendBlocks(BlockCollection blocks, string markdown)
        {
            if (String.IsNullOrWhiteSpace(markdown)) return;
            Block previous = blocks.LastBlock;
            try { MarkdownBlocks.Append(blocks, markdown); }
            catch (ArgumentException) { FallBackToText(blocks, previous, markdown); }
            catch (InvalidOperationException) { FallBackToText(blocks, previous, markdown); }
        }

        private static void FallBackToText(BlockCollection blocks, Block previous, string markdown)
        {
            while (blocks.LastBlock != previous && blocks.LastBlock != null) blocks.Remove(blocks.LastBlock);
            blocks.Add(new Paragraph(new Run(markdown)) { Margin = new Thickness(0, 2, 0, 4) });
        }
    }
}
