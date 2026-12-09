using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CombatEditor.Authoring
{
    public enum CombatManualBlockKind { Heading, Paragraph, ListItem, Code, Image }

    public sealed class CombatManualBlock
    {
        public CombatManualBlockKind Kind { get; internal set; }
        public string Text { get; internal set; }
        public int Level { get; internal set; }
        public int Index { get; internal set; }
        public string Section { get; internal set; }
        public string ImagePath { get; internal set; }
    }

    public sealed class CombatManualChapter
    {
        public string Id { get; private set; }
        public string Title { get; private set; }
        public string Source { get; private set; }
        public string DocumentationDirectory { get; private set; }
        public IReadOnlyList<CombatManualBlock> Blocks => blocks;
        readonly List<CombatManualBlock> blocks = new List<CombatManualBlock>();

        public static CombatManualChapter Parse(string id, string source, string documentationDirectory = null)
        {
            var chapter = new CombatManualChapter { Id = id ?? "", Source = source ?? "", DocumentationDirectory = documentationDirectory, Title = Path.GetFileNameWithoutExtension(id ?? "使用说明") };
            string section = "";
            var paragraph = new StringBuilder();
            var code = new StringBuilder();
            bool inCode = false, foundTitle = false;
            Action flushParagraph = () =>
            {
                if (paragraph.Length == 0) return;
                chapter.Add(CombatManualBlockKind.Paragraph, PlainInline(paragraph.ToString()), 0, section);
                paragraph.Clear();
            };
            foreach (string raw in chapter.Source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = raw.TrimEnd(), trimmed = line.Trim();
                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    flushParagraph();
                    if (inCode) { chapter.Add(CombatManualBlockKind.Code, code.ToString().TrimEnd('\n'), 0, section); code.Clear(); }
                    inCode = !inCode; continue;
                }
                if (inCode) { code.Append(line).Append('\n'); continue; }
                if (trimmed.Length == 0) { flushParagraph(); continue; }
                var image = Regex.Match(trimmed, @"^!\[([^\]]*)\]\(([^)]+)\)$");
                if (image.Success)
                {
                    flushParagraph();
                    chapter.Add(CombatManualBlockKind.Image, PlainInline(image.Groups[1].Value), 0, section);
                    chapter.blocks[chapter.blocks.Count - 1].ImagePath = image.Groups[2].Value.Trim();
                    continue;
                }
                var heading = Regex.Match(trimmed, @"^(#{1,3})\s+(.+?)\s*#*\s*$");
                if (heading.Success)
                {
                    flushParagraph();
                    int level = heading.Groups[1].Length;
                    string text = PlainInline(heading.Groups[2].Value);
                    if (level == 1 && !foundTitle) { chapter.Title = text; foundTitle = true; }
                    section = text;
                    chapter.Add(CombatManualBlockKind.Heading, text, level, section); continue;
                }
                var list = Regex.Match(trimmed, @"^(?:[-*+]\s+|\d+[.)、]\s+)(.+)$");
                if (list.Success)
                {
                    flushParagraph();
                    int level = (line.Length - line.TrimStart().Length) / 2;
                    string prefix = Regex.IsMatch(trimmed, @"^\d") ? trimmed.Substring(0, list.Groups[1].Index) : "• ";
                    chapter.Add(CombatManualBlockKind.ListItem, prefix + PlainInline(list.Groups[1].Value), level, section); continue;
                }
                if (paragraph.Length > 0) paragraph.Append(' ');
                paragraph.Append(trimmed);
            }
            flushParagraph();
            if (inCode && code.Length > 0) chapter.Add(CombatManualBlockKind.Code, code.ToString().TrimEnd('\n'), 0, section);
            return chapter;
        }

        void Add(CombatManualBlockKind kind, string text, int level, string section)
        {
            blocks.Add(new CombatManualBlock { Kind = kind, Text = text, Level = level, Section = section, Index = blocks.Count });
        }

        public static string PlainInline(string text)
        {
            string value = Regex.Replace(text ?? "", @"\[([^\]]+)\]\(([^)]+)\)", "$1");
            value = Regex.Replace(value, @"`([^`]+)`", "$1");
            return value.Replace("**", "").Replace("__", "");
        }
    }

    public sealed class CombatManualSearchResult
    {
        public CombatManualChapter Chapter { get; internal set; }
        public CombatManualBlock Block { get; internal set; }
        public string Excerpt { get; internal set; }
    }

    public static class CombatManualSearch
    {
        public static IReadOnlyList<CombatManualSearchResult> Find(IEnumerable<CombatManualChapter> chapters, string query)
        {
            var result = new List<CombatManualSearchResult>();
            string[] terms = Regex.Split((query ?? "").Trim(), @"\s+").Where(term => term.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (terms.Length == 0 || chapters == null) return result;
            foreach (var chapter in chapters)
            {
                if (chapter == null) continue;
                foreach (var block in chapter.Blocks)
                {
                    string searchable = chapter.Title + "\n" + block.Section + "\n" + block.Text;
                    if (!terms.All(term => searchable.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                    string text = block.Text.Replace('\n', ' ');
                    int firstMatch = terms.Select(term => text.IndexOf(term, StringComparison.OrdinalIgnoreCase)).Where(index => index >= 0).DefaultIfEmpty(0).Min();
                    int start = Math.Max(0, firstMatch - 25), length = Math.Min(110, text.Length - start);
                    result.Add(new CombatManualSearchResult { Chapter = chapter, Block = block,
                        Excerpt = (start > 0 ? "…" : "") + text.Substring(start, length) + (start + length < text.Length ? "…" : "") });
                }
            }
            // Paragraph matches precede matches inherited only from a chapter or section title.
            // This keeps a common term such as Buff useful in a long, fully indexed manual.
            return result.OrderByDescending(match => terms.Count(term => match.Block.Text.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)).ToArray();
        }

        public static IReadOnlyList<CombatManualChapter> LoadDirectory(string directory)
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return Array.Empty<CombatManualChapter>();
            return Directory.GetFiles(directory, "*.md", SearchOption.TopDirectoryOnly).OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                .Select(path => CombatManualChapter.Parse(Path.GetFileName(path), File.ReadAllText(path, Encoding.UTF8), directory)).ToArray();
        }
    }
}
