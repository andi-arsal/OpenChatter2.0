using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenChatter2._0.UI
{
    public class Segment
    {
        public bool IsCode;
        public string Language;
        public string Text;
    }

    /// <summary>Markdown ringan: blok kode dipisah, sisanya diubah ke RTF.</summary>
    public static class Markdown
    {
        private static readonly Regex Inline = new Regex(
            @"(`(?<code>[^`\n]+)`)|(\*\*(?<bold>[^\n]+?)\*\*)|(__(?<bold2>[^_\n]+?)__)|" +
            @"((?<![\*\w])\*(?<ital>[^\*\s][^\*\n]*?)\*(?![\*\w]))|" +
            @"(\[(?<label>[^\]\n]+)\]\((?<url>[^)\s]+)\))");

        public static List<Segment> Split(string markdown)
        {
            var segments = new List<Segment>();
            var buffer = new StringBuilder();
            bool inCode = false;
            string language = "";

            Action flush = () =>
            {
                string text = buffer.ToString().Trim('\n');
                if (inCode || text.Trim().Length > 0)
                    segments.Add(new Segment { IsCode = inCode, Language = language, Text = text });
                buffer.Clear();
            };

            foreach (string line in (markdown ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    flush();
                    inCode = !inCode;
                    language = inCode ? trimmed.Substring(3).Trim() : "";
                    continue;
                }
                buffer.Append(line).Append('\n');
            }
            flush(); // blok kode yang belum ditutup (masih streaming) tetap tampil sebagai kode
            return segments;
        }

        public static string ToRtf(string markdown, Color textColor)
        {
            var rtf = new StringBuilder();
            rtf.Append(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}{\f1 Consolas;}}");
            rtf.Append(@"{\colortbl ;");
            AppendColor(rtf, textColor);
            AppendColor(rtf, Color.FromArgb(255, 190, 120)); // kode inline
            AppendColor(rtf, Color.FromArgb(165, 165, 165)); // kutipan
            rtf.Append(@"}\uc1\cf1\fs21 ");

            string[] lines = markdown.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                AppendLine(rtf, lines[i].TrimEnd());
                if (i < lines.Length - 1)
                    rtf.Append(@"\par ");
            }
            rtf.Append('}');
            return rtf.ToString();
        }

        private static void AppendLine(StringBuilder rtf, string line)
        {
            rtf.Append(@"\pard\li0\fi0 ");

            var heading = Regex.Match(line, @"^(#{1,6})\s+(.*)$");
            if (heading.Success)
            {
                int size = heading.Groups[1].Length == 1 ? 30 : heading.Groups[1].Length == 2 ? 26 : 23;
                rtf.Append(@"{\b\fs").Append(size).Append(' ');
                AppendInline(rtf, heading.Groups[2].Value);
                rtf.Append('}');
                return;
            }
            if (Regex.IsMatch(line, @"^\s*([-*_])(\s*\1){2,}\s*$"))
            {
                rtf.Append(@"{\cf3 ");
                Escape(rtf, new string('─', 24));
                rtf.Append('}');
                return;
            }
            if (line.TrimStart().StartsWith("|", StringComparison.Ordinal))
            {
                rtf.Append(@"{\f1\fs19 ");
                Escape(rtf, line.Replace("**", ""));
                rtf.Append('}');
                return;
            }
            var bullet = Regex.Match(line, @"^(\s*)[-*+]\s+(.*)$");
            if (bullet.Success)
            {
                int indent = 300 + bullet.Groups[1].Length / 2 * 240;
                rtf.Append(@"\li").Append(indent).Append(@"\fi-220 ");
                Escape(rtf, "•  ");
                AppendInline(rtf, bullet.Groups[2].Value);
                return;
            }
            if (line.StartsWith(">", StringComparison.Ordinal))
            {
                rtf.Append(@"\li200 {\cf3\i ");
                AppendInline(rtf, line.TrimStart('>', ' '));
                rtf.Append('}');
                return;
            }
            AppendInline(rtf, line);
        }

        private static void AppendInline(StringBuilder rtf, string text)
        {
            int position = 0;
            foreach (Match match in Inline.Matches(text))
            {
                Escape(rtf, text.Substring(position, match.Index - position));
                if (match.Groups["code"].Success)
                {
                    rtf.Append(@"{\f1\cf2 ");
                    Escape(rtf, match.Groups["code"].Value);
                    rtf.Append('}');
                }
                else if (match.Groups["bold"].Success || match.Groups["bold2"].Success)
                {
                    rtf.Append(@"{\b ");
                    AppendInline(rtf, match.Groups["bold"].Success ? match.Groups["bold"].Value : match.Groups["bold2"].Value);
                    rtf.Append('}');
                }
                else if (match.Groups["ital"].Success)
                {
                    rtf.Append(@"{\i ");
                    AppendInline(rtf, match.Groups["ital"].Value);
                    rtf.Append('}');
                }
                else
                {
                    string label = match.Groups["label"].Value;
                    string url = match.Groups["url"].Value;
                    // URL ditampilkan utuh agar pengguna tahu tujuannya dan bisa diklik.
                    Escape(rtf, label == url ? url : label + " (" + url + ")");
                }
                position = match.Index + match.Length;
            }
            Escape(rtf, text.Substring(position));
        }

        private static void Escape(StringBuilder rtf, string text)
        {
            foreach (char c in text)
            {
                if (c == '\\' || c == '{' || c == '}')
                    rtf.Append('\\').Append(c);
                else if (c == '\t')
                    rtf.Append(@"\tab ");
                else if (c > 127)
                    rtf.Append(@"\u").Append((short)c).Append('?');
                else
                    rtf.Append(c);
            }
        }

        private static void AppendColor(StringBuilder rtf, Color color)
        {
            rtf.Append(@"\red").Append(color.R).Append(@"\green").Append(color.G).Append(@"\blue").Append(color.B).Append(';');
        }
    }
}
