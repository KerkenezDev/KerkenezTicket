using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace KerkenezTicket.UI.Controls
{
    public static class MarkdownRtfConverter
    {
        private static readonly Regex HeadingRegex = new(@"^\s{0,3}(#{1,6})\s+(.+?)(?:\s+#+)?\s*$", RegexOptions.Compiled);
        private static readonly Regex OrderedListRegex = new(@"^(\s*)(\d+)[.)]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex UnorderedListRegex = new(@"^(\s*)[-*+]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex TableSeparatorRegex = new(@"^\s*\|?(?:\s*:?-{3,}:?\s*\|)+\s*:?-{3,}:?\s*\|?\s*$|^\s*\|\s*:?-{3,}:?\s*\|?\s*$", RegexOptions.Compiled);

        public static string ConvertToRtf(string? markdown, string? emptyPlaceholder = null)
        {
            var sb = new StringBuilder();
            sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0\nouicompat\uc1");
            sb.Append(@"{\fonttbl{\f0\fnil\fcharset0 Segoe UI;}{\f1\fmodern\fcharset0 Consolas;}}");
            sb.Append(@"{\colortbl ;");
            sb.Append(@"\red17\green24\blue39;");    // cf1: #111827 primary
            sb.Append(@"\red75\green85\blue99;");    // cf2: #4B5563 muted / quote
            sb.Append(@"\red0\green102\blue204;");   // cf3: #0066CC link / accent
            sb.Append(@"\red15\green76\blue129;");   // cf4: #0F4C81 inline code text
            sb.Append(@"\red238\green242\blue246;"); // cf5: #EEF2F6 code highlight bg
            sb.Append(@"\red30\green41\blue59;");    // cf6: #1E293B code block text
            sb.Append(@"\red22\green163\blue74;");   // cf7: #16A34A checked task
            sb.Append(@"\red203\green213\blue225;"); // cf8: #CBD5E1 rule / divider
            sb.Append(@"\red100\green116\blue139;"); // cf9: #64748B bullet / quote bar
            sb.Append('}');
            sb.Append(@"\viewkind4\pard\f0\fs19\cf1\sa80\sl260\slmult1 ");

            if (string.IsNullOrWhiteSpace(markdown))
            {
                if (!string.IsNullOrWhiteSpace(emptyPlaceholder))
                {
                    sb.Append(@"{\cf2\i ");
                    AppendEscapedRtf(sb, emptyPlaceholder);
                    sb.Append('}');
                }
                sb.Append(@"\par}");
                return sb.ToString();
            }

            string normalized = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = normalized.Split('\n');

            int i = 0;
            bool firstBlock = true;

            void BeginBlock(string prefixFormat)
            {
                if (!firstBlock)
                {
                    sb.Append(@"\pard");
                }
                firstBlock = false;
                sb.Append(prefixFormat);
            }

            while (i < lines.Length)
            {
                string line = lines[i];

                if (string.IsNullOrWhiteSpace(line))
                {
                    i++;
                    continue;
                }

                // 1. Fenced Code Block
                if (TryGetFenceOpening(line, out char fenceChar, out int fenceLen))
                {
                    i++;
                    var codeLines = new List<string>();
                    while (i < lines.Length && !IsFenceClosing(lines[i], fenceChar, fenceLen))
                    {
                        codeLines.Add(lines[i]);
                        i++;
                    }
                    if (i < lines.Length) i++; // consume closing fence

                    BeginBlock(@"\f1\fs17\cf6\highlight5\li160\ri120\sa100\sl240\slmult1 ");
                    if (codeLines.Count == 0)
                    {
                        sb.Append(' ');
                    }
                    else
                    {
                        for (int c = 0; c < codeLines.Count; c++)
                        {
                            if (c > 0) sb.Append(@"\line ");
                            AppendEscapedRtf(sb, codeLines[c]);
                        }
                    }
                    sb.Append(@"\highlight0\par ");
                    continue;
                }

                // 2. Horizontal Rule
                if (IsHorizontalRule(line))
                {
                    BeginBlock(@"\f0\fs16\cf8\sb60\sa80 ");
                    AppendEscapedRtf(sb, new string('─', 44));
                    sb.Append(@"\cf1\par ");
                    i++;
                    continue;
                }

                // 3. ATX Heading
                var hMatch = HeadingRegex.Match(line);
                if (hMatch.Success)
                {
                    int level = hMatch.Groups[1].Value.Length;
                    string headingText = hMatch.Groups[2].Value.Trim();
                    int fs = level switch
                    {
                        1 => 27,
                        2 => 23,
                        3 => 20,
                        _ => 19
                    };
                    int sbSpace = level <= 2 ? 120 : 80;
                    BeginBlock($@"\f0\fs{fs}\cf1\b\sb{sbSpace}\sa80\sl260\slmult1 ");
                    AppendInlineMarkdown(sb, headingText, baseBold: true, baseItalic: false);
                    sb.Append(@"\b0\par ");
                    i++;
                    continue;
                }

                // 4. Markdown Table
                if (i + 1 < lines.Length && line.Contains('|') && TableSeparatorRegex.IsMatch(lines[i + 1]))
                {
                    var tableRows = new List<List<string>>();
                    tableRows.Add(SplitTableRow(line));
                    i += 2; // skip header + separator

                    while (i < lines.Length && !string.IsNullOrWhiteSpace(lines[i]) && lines[i].Contains('|') && !TryGetFenceOpening(lines[i], out _, out _))
                    {
                        tableRows.Add(SplitTableRow(lines[i]));
                        i++;
                    }

                    RenderTable(sb, tableRows, BeginBlock);
                    continue;
                }

                // 5. Blockquote
                if (IsBlockquoteLine(line))
                {
                    var quoteLines = new List<string>();
                    while (i < lines.Length && IsBlockquoteLine(lines[i]))
                    {
                        quoteLines.Add(StripBlockquotePrefix(lines[i]));
                        i++;
                    }

                    BeginBlock(@"\f0\fs19\cf2\li240\ri120\sa80\sl260\slmult1 ");
                    for (int q = 0; q < quoteLines.Count; q++)
                    {
                        if (q > 0) sb.Append(@"\line ");
                        sb.Append(@"{\cf9\b │ \b0}");
                        sb.Append(@"{\i ");
                        AppendInlineMarkdown(sb, quoteLines[q], baseBold: false, baseItalic: true);
                        sb.Append('}');
                    }
                    sb.Append(@"\cf1\par ");
                    continue;
                }

                // 6. Unordered / Task List
                var ulMatch = UnorderedListRegex.Match(line);
                if (ulMatch.Success)
                {
                    while (i < lines.Length)
                    {
                        var m = UnorderedListRegex.Match(lines[i]);
                        if (!m.Success) break;

                        int indentSpaces = m.Groups[1].Value.Replace("\t", "    ").Length;
                        int level = Math.Min(4, indentSpaces / 2);
                        string itemText = m.Groups[2].Value;

                        int li = 220 + (level * 240);
                        BeginBlock($@"\f0\fs19\cf1\li{li}\fi-180\sa50\sl255\slmult1 ");

                        if (itemText.StartsWith("[ ] ", StringComparison.Ordinal))
                        {
                            sb.Append(@"{\cf9 ");
                            AppendEscapedRtf(sb, "☐ ");
                            sb.Append('}');
                            AppendInlineMarkdown(sb, itemText.Substring(4), baseBold: false, baseItalic: false);
                        }
                        else if (itemText.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase))
                        {
                            sb.Append(@"{\cf7\b ");
                            AppendEscapedRtf(sb, "☑ ");
                            sb.Append(@"\b0}");
                            AppendInlineMarkdown(sb, itemText.Substring(4), baseBold: false, baseItalic: false);
                        }
                        else
                        {
                            string bullet = level > 0 ? "◦ " : "• ";
                            sb.Append(@"{\cf9\b ");
                            AppendEscapedRtf(sb, bullet);
                            sb.Append(@"\b0}");
                            AppendInlineMarkdown(sb, itemText, baseBold: false, baseItalic: false);
                        }

                        sb.Append(@"\par ");
                        i++;
                    }
                    continue;
                }

                // 7. Ordered List
                var olMatch = OrderedListRegex.Match(line);
                if (olMatch.Success)
                {
                    while (i < lines.Length)
                    {
                        var m = OrderedListRegex.Match(lines[i]);
                        if (!m.Success) break;

                        int indentSpaces = m.Groups[1].Value.Replace("\t", "    ").Length;
                        int level = Math.Min(4, indentSpaces / 2);
                        string num = m.Groups[2].Value;
                        string itemText = m.Groups[3].Value;

                        int li = 260 + (level * 240);
                        BeginBlock($@"\f0\fs19\cf1\li{li}\fi-240\sa50\sl255\slmult1 ");
                        sb.Append(@"{\cf9\b ");
                        AppendEscapedRtf(sb, $"{num}. ");
                        sb.Append(@"\b0}");
                        AppendInlineMarkdown(sb, itemText, baseBold: false, baseItalic: false);
                        sb.Append(@"\par ");
                        i++;
                    }
                    continue;
                }

                // 8. Paragraph
                var paraLines = new List<string>();
                while (i < lines.Length && !IsBlockBoundary(lines, i))
                {
                    paraLines.Add(lines[i]);
                    i++;
                }

                BeginBlock(@"\f0\fs19\cf1\sa80\sl260\slmult1 ");
                for (int p = 0; p < paraLines.Count; p++)
                {
                    string pLine = paraLines[p];
                    bool hardBreak = pLine.EndsWith("  ", StringComparison.Ordinal) || pLine.EndsWith("\\", StringComparison.Ordinal);
                    string trimmedLine = pLine.EndsWith("\\", StringComparison.Ordinal)
                        ? pLine.Substring(0, pLine.Length - 1).TrimEnd()
                        : pLine.Trim();

                    if (p > 0)
                    {
                        bool prevHardBreak = paraLines[p - 1].EndsWith("  ", StringComparison.Ordinal) || paraLines[p - 1].EndsWith("\\", StringComparison.Ordinal);
                        sb.Append(prevHardBreak ? @"\line " : " ");
                    }
                    AppendInlineMarkdown(sb, trimmedLine, baseBold: false, baseItalic: false);
                }
                sb.Append(@"\par ");
            }

            sb.Append('}');
            return sb.ToString();
        }

        private static void RenderTable(StringBuilder sb, List<List<string>> rows, Action<string> beginBlock)
        {
            if (rows.Count == 0) return;

            int colCount = rows.Max(r => r.Count);
            if (colCount == 0) return;

            int[] widths = new int[colCount];
            foreach (var row in rows)
            {
                for (int c = 0; c < colCount; c++)
                {
                    string cell = c < row.Count ? StripSimpleMarkdownForWidth(row[c]) : "";
                    widths[c] = Math.Max(widths[c], Math.Min(36, Math.Max(3, cell.Length)));
                }
            }

            beginBlock(@"\f1\fs17\cf1\sa90\sl240\slmult1 ");
            for (int r = 0; r < rows.Count; r++)
            {
                if (r > 0) sb.Append(@"\line ");
                var row = rows[r];

                if (r == 0)
                {
                    sb.Append(@"{\b\cf3 ");
                    AppendTableRowCells(sb, row, widths);
                    sb.Append(@"}");
                    sb.Append(@"\line {\cf8 ");
                    for (int c = 0; c < colCount; c++)
                    {
                        if (c > 0) AppendEscapedRtf(sb, "-+-");
                        AppendEscapedRtf(sb, new string('-', widths[c]));
                    }
                    sb.Append(@"}");
                }
                else
                {
                    AppendTableRowCells(sb, row, widths);
                }
            }
            sb.Append(@"\par ");
        }

        private static void AppendTableRowCells(StringBuilder sb, List<string> row, int[] widths)
        {
            for (int c = 0; c < widths.Length; c++)
            {
                if (c > 0) AppendEscapedRtf(sb, " | ");
                string rawCell = c < row.Count ? row[c].Trim() : "";
                string clean = StripSimpleMarkdownForWidth(rawCell);
                if (clean.Length > widths[c])
                {
                    clean = clean.Substring(0, Math.Max(1, widths[c] - 1)) + "…";
                }
                AppendEscapedRtf(sb, clean.PadRight(widths[c]));
            }
        }

        private static string StripSimpleMarkdownForWidth(string text)
        {
            return (text ?? "")
                .Replace("`", "")
                .Replace("**", "")
                .Replace("__", "")
                .Replace("~~", "");
        }

        private static List<string> SplitTableRow(string line)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith('|')) trimmed = trimmed.Substring(1);
            if (trimmed.EndsWith('|') && !trimmed.EndsWith("\\|", StringComparison.Ordinal))
            {
                trimmed = trimmed.Substring(0, trimmed.Length - 1);
            }

            var cells = new List<string>();
            var current = new StringBuilder();
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (trimmed[i] == '\\' && i + 1 < trimmed.Length && trimmed[i + 1] == '|')
                {
                    current.Append('|');
                    i++;
                }
                else if (trimmed[i] == '|')
                {
                    cells.Add(current.ToString().Trim());
                    current.Clear();
                }
                else
                {
                    current.Append(trimmed[i]);
                }
            }
            cells.Add(current.ToString().Trim());
            return cells;
        }

        private static bool IsBlockBoundary(string[] lines, int idx)
        {
            string line = lines[idx];
            if (string.IsNullOrWhiteSpace(line)) return true;
            if (TryGetFenceOpening(line, out _, out _)) return true;
            if (IsHorizontalRule(line)) return true;
            if (HeadingRegex.IsMatch(line)) return true;
            if (IsBlockquoteLine(line)) return true;
            if (UnorderedListRegex.IsMatch(line)) return true;
            if (OrderedListRegex.IsMatch(line)) return true;
            if (idx + 1 < lines.Length && line.Contains('|') && TableSeparatorRegex.IsMatch(lines[idx + 1])) return true;
            return false;
        }

        private static bool TryGetFenceOpening(string line, out char fenceChar, out int fenceLen)
        {
            fenceChar = '\0';
            fenceLen = 0;
            string trimmed = line.TrimStart();
            if (trimmed.Length < 3) return false;
            if (trimmed[0] != '`' && trimmed[0] != '~') return false;

            char ch = trimmed[0];
            int count = 0;
            while (count < trimmed.Length && trimmed[count] == ch) count++;
            if (count < 3) return false;

            // Backtick info strings cannot contain backticks
            if (ch == '`' && trimmed.Substring(count).Contains('`')) return false;

            fenceChar = ch;
            fenceLen = count;
            return true;
        }

        private static bool IsFenceClosing(string line, char fenceChar, int minLen)
        {
            string trimmed = line.Trim();
            if (trimmed.Length < minLen) return false;
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (trimmed[i] != fenceChar) return false;
            }
            return true;
        }

        private static bool IsHorizontalRule(string line)
        {
            string compact = line.Replace(" ", "").Replace("\t", "");
            if (compact.Length < 3) return false;
            char first = compact[0];
            if (first != '-' && first != '*' && first != '_') return false;
            for (int i = 1; i < compact.Length; i++)
            {
                if (compact[i] != first) return false;
            }
            return true;
        }

        private static bool IsBlockquoteLine(string line)
        {
            string trimmed = line.TrimStart();
            return trimmed.StartsWith('>');
        }

        private static string StripBlockquotePrefix(string line)
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("> ", StringComparison.Ordinal)) return trimmed.Substring(2);
            if (trimmed.StartsWith('>')) return trimmed.Substring(1);
            return trimmed;
        }

        private static void AppendInlineMarkdown(StringBuilder sb, string text, bool baseBold, bool baseItalic)
        {
            int i = 0;
            int len = text.Length;

            while (i < len)
            {
                char ch = text[i];

                // 1. Backslash escape
                if (ch == '\\' && i + 1 < len && IsEscapable(text[i + 1]))
                {
                    AppendEscapedRtfChar(sb, text[i + 1]);
                    i += 2;
                    continue;
                }

                // 2. Inline code `...`
                if (ch == '`')
                {
                    int close = text.IndexOf('`', i + 1);
                    if (close > i + 1)
                    {
                        string code = text.Substring(i + 1, close - i - 1);
                        sb.Append(@"{\f1\fs18\cf4\highlight5 ");
                        AppendEscapedRtf(sb, code);
                        sb.Append(@"\highlight0}");
                        i = close + 1;
                        continue;
                    }
                }

                // 3. Markdown Link [label](url)
                if (ch == '[' && TryParseLink(text, i, out string label, out string url, out int afterLinkIdx))
                {
                    sb.Append(@"{\cf3\ul ");
                    AppendInlineMarkdown(sb, label, baseBold, baseItalic);
                    sb.Append('}');

                    if ((url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                         url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) &&
                        !string.Equals(label.Trim(), url.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        sb.Append(@" {\cf2\fs17 (}{\cf3\fs17 ");
                        AppendEscapedRtf(sb, url.Trim());
                        sb.Append(@"}{\cf2\fs17 )}");
                    }

                    i = afterLinkIdx;
                    continue;
                }

                // 4. ***bold italic***
                if (i + 2 < len && ((text[i] == '*' && text[i + 1] == '*' && text[i + 2] == '*') ||
                                    (text[i] == '_' && text[i + 1] == '_' && text[i + 2] == '_' && CanOpenUnderscore(text, i, 3))))
                {
                    string delim = text.Substring(i, 3);
                    int close = FindClosingDelimiter(text, i + 3, delim, requireWordBoundary: delim[0] == '_');
                    if (close > i + 3)
                    {
                        sb.Append(@"{\b\i ");
                        AppendInlineMarkdown(sb, text.Substring(i + 3, close - i - 3), baseBold: true, baseItalic: true);
                        sb.Append(@"}");
                        i = close + 3;
                        continue;
                    }
                }

                // 5. **bold** or __bold__
                if (i + 1 < len && ((text[i] == '*' && text[i + 1] == '*') ||
                                    (text[i] == '_' && text[i + 1] == '_' && CanOpenUnderscore(text, i, 2))))
                {
                    string delim = text.Substring(i, 2);
                    int close = FindClosingDelimiter(text, i + 2, delim, requireWordBoundary: delim[0] == '_');
                    if (close > i + 2)
                    {
                        sb.Append(@"{\b ");
                        AppendInlineMarkdown(sb, text.Substring(i + 2, close - i - 2), baseBold: true, baseItalic);
                        sb.Append(@"}");
                        i = close + 2;
                        continue;
                    }
                }

                // 6. ~~strikethrough~~
                if (i + 1 < len && text[i] == '~' && text[i + 1] == '~')
                {
                    int close = FindClosingDelimiter(text, i + 2, "~~", requireWordBoundary: false);
                    if (close > i + 2)
                    {
                        sb.Append(@"{\strike\cf2 ");
                        AppendInlineMarkdown(sb, text.Substring(i + 2, close - i - 2), baseBold, baseItalic);
                        sb.Append(@"}");
                        i = close + 2;
                        continue;
                    }
                }

                // 7. *italic* or _italic_
                if ((ch == '*' && CanOpenAsterisk(text, i)) ||
                    (ch == '_' && CanOpenUnderscore(text, i, 1)))
                {
                    string delim = ch.ToString();
                    int close = FindClosingDelimiter(text, i + 1, delim, requireWordBoundary: ch == '_');
                    if (close > i + 1)
                    {
                        sb.Append(@"{\i ");
                        AppendInlineMarkdown(sb, text.Substring(i + 1, close - i - 1), baseBold, baseItalic: true);
                        sb.Append(@"}");
                        i = close + 1;
                        continue;
                    }
                }

                AppendEscapedRtfChar(sb, ch);
                i++;
            }
        }

        private static bool CanOpenAsterisk(string text, int idx)
        {
            if (idx + 1 >= text.Length) return false;
            return !char.IsWhiteSpace(text[idx + 1]) && text[idx + 1] != '*';
        }

        private static bool CanOpenUnderscore(string text, int idx, int delimLen)
        {
            if (idx > 0 && char.IsLetterOrDigit(text[idx - 1])) return false;
            if (idx + delimLen >= text.Length) return false;
            return !char.IsWhiteSpace(text[idx + delimLen]);
        }

        private static int FindClosingDelimiter(string text, int startIdx, string delim, bool requireWordBoundary)
        {
            int pos = startIdx;
            while (pos <= text.Length - delim.Length)
            {
                int found = text.IndexOf(delim, pos, StringComparison.Ordinal);
                if (found < 0) return -1;

                if (found > startIdx && !char.IsWhiteSpace(text[found - 1]))
                {
                    if (!requireWordBoundary || found + delim.Length >= text.Length || !char.IsLetterOrDigit(text[found + delim.Length]))
                    {
                        return found;
                    }
                }

                pos = found + 1;
            }
            return -1;
        }

        private static bool TryParseLink(string text, int openBracketIdx, out string label, out string url, out int afterIdx)
        {
            label = "";
            url = "";
            afterIdx = -1;

            int closeBracket = text.IndexOf(']', openBracketIdx + 1);
            if (closeBracket <= openBracketIdx + 1) return false;
            if (closeBracket + 1 >= text.Length || text[closeBracket + 1] != '(') return false;

            int depth = 1;
            int pos = closeBracket + 2;
            while (pos < text.Length && depth > 0)
            {
                if (text[pos] == '(') depth++;
                else if (text[pos] == ')') depth--;
                if (depth == 0) break;
                pos++;
            }

            if (depth != 0) return false;

            label = text.Substring(openBracketIdx + 1, closeBracket - openBracketIdx - 1);
            url = text.Substring(closeBracket + 2, pos - (closeBracket + 2)).Trim();
            if (string.IsNullOrWhiteSpace(url)) return false;

            afterIdx = pos + 1;
            return true;
        }

        private static bool IsEscapable(char c)
        {
            return c is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '(' or ')' or '#' or '+' or '-' or '.' or '!' or '~' or '|';
        }

        private static void AppendEscapedRtf(StringBuilder sb, string text)
        {
            foreach (char c in text)
            {
                AppendEscapedRtfChar(sb, c);
            }
        }

        private static void AppendEscapedRtfChar(StringBuilder sb, char c)
        {
            switch (c)
            {
                case '\\':
                    sb.Append(@"\\");
                    break;
                case '{':
                    sb.Append(@"\{");
                    break;
                case '}':
                    sb.Append(@"\}");
                    break;
                case '\t':
                    sb.Append(@"    ");
                    break;
                case '\r':
                case '\n':
                    break;
                default:
                    if (c > 127)
                    {
                        sb.Append($@"\u{(short)c}?");
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
    }
}
