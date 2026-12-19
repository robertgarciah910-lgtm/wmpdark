using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace WmpDark.Metadata
{
    /// <summary>
    /// Label to collection facet, decided by the table in <c>facet.csv</c> and never by
    /// the model. The table order is the priority: the first matching row wins. An empty
    /// label, "Not On Label" and the other generic markers mean "sin determinar", which is
    /// a real answer, not a failure.
    /// </summary>
    internal static class FacetRules
    {
        public const string Undetermined = "sin determinar";

        private static readonly string[] GenericLabels =
        {
            string.Empty, "not on label", "unknown", "none", "n a", "various"
        };

        private static readonly object Gate = new object();
        private static List<Rule> _rules = new List<Rule>();
        private static DateTime _stamp = DateTime.MinValue;

        /// <summary>The CSV beside the executable, or the copy in the Metadata folder.</summary>
        public static string FilePath
        {
            get
            {
                string beside = Path.Combine(AppContext.BaseDirectory, "facet.csv");
                if (File.Exists(beside))
                {
                    return beside;
                }

                string nested = Path.Combine(AppContext.BaseDirectory, "Metadata", "facet.csv");
                return File.Exists(nested) ? nested : beside;
            }
        }

        public static int RuleCount
        {
            get
            {
                Load();
                lock (Gate)
                {
                    return _rules.Count;
                }
            }
        }

        /// <summary>Facet for one label. Unknown labels stay "sin determinar" on purpose.</summary>
        public static string Resolve(string? label)
        {
            string key = Normalize(label);
            if (key.Length == 0 || IsGeneric(key))
            {
                return Undetermined;
            }

            Load();

            lock (Gate)
            {
                foreach (Rule rule in _rules)
                {
                    if (rule.Pattern.IsMatch(key))
                    {
                        return rule.Facet;
                    }
                }
            }

            return Undetermined;
        }

        /// <summary>
        /// The first label that is not the generic self-released marker. Discogs lists
        /// "Not On Label" alongside a real editor on some releases; the editor wins.
        /// </summary>
        public static string EditorLabel(IEnumerable<string>? labels)
        {
            if (labels is null)
            {
                return string.Empty;
            }

            var clean = new List<string>();
            foreach (string label in labels)
            {
                string trimmed = (label ?? string.Empty).Trim();
                if (trimmed.Length > 0)
                {
                    clean.Add(trimmed);
                }
            }

            foreach (string label in clean)
            {
                if (!IsGenericLabel(label))
                {
                    return label;
                }
            }

            return clean.Count > 0 ? clean[0] : string.Empty;
        }

        /// <summary>True for empty labels and the autoeditado markers the sources report.</summary>
        public static bool IsGenericLabel(string? label)
        {
            string key = Normalize(label);
            return key.Length == 0 || IsGeneric(key);
        }

        private static bool IsGeneric(string key)
        {
            foreach (string marker in GenericLabels)
            {
                if (key == marker)
                {
                    return true;
                }
            }

            return key.StartsWith("not on label", StringComparison.Ordinal);
        }

        /// <summary>Lowercase, accents folded, punctuation collapsed to single spaces.</summary>
        public static string Normalize(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            string decomposed = value.Normalize(NormalizationForm.FormD);
            var buffer = new StringBuilder(decomposed.Length);
            bool space = false;

            foreach (char c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                {
                    continue;
                }

                if (char.IsLetterOrDigit(c))
                {
                    if (space && buffer.Length > 0)
                    {
                        buffer.Append(' ');
                    }

                    buffer.Append(char.ToLowerInvariant(c));
                    space = false;
                }
                else
                {
                    space = true;
                }
            }

            return buffer.ToString();
        }

        /// <summary>Reads the table once and again only when the file changes on disk.</summary>
        private static void Load()
        {
            string path = FilePath;
            DateTime stamp;

            try
            {
                if (!File.Exists(path))
                {
                    return;
                }

                stamp = File.GetLastWriteTimeUtc(path);
            }
            catch (Exception)
            {
                return;
            }

            lock (Gate)
            {
                if (stamp == _stamp)
                {
                    return;
                }

                try
                {
                    var loaded = new List<Rule>();
                    foreach (string line in File.ReadAllLines(path))
                    {
                        string row = line.Trim();
                        if (row.Length == 0 || row.StartsWith("#", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        string[] cells = row.Split(';');
                        if (cells.Length < 2)
                        {
                            continue;
                        }

                        string pattern = cells[0].Trim();
                        string facet = cells[1].Trim();
                        if (pattern.Length == 0 || facet.Length == 0)
                        {
                            continue;
                        }

                        try
                        {
                            loaded.Add(new Rule
                            {
                                Pattern = new Regex(
                                    pattern,
                                    RegexOptions.CultureInvariant | RegexOptions.IgnoreCase),
                                Facet = facet
                            });
                        }
                        catch (ArgumentException)
                        {
                            // A malformed row must not take the rest of the table with it.
                        }
                    }

                    if (loaded.Count > 0)
                    {
                        _rules = loaded;
                        _stamp = stamp;
                    }
                }
                catch (Exception)
                {
                    // A half-written table keeps the previous rules.
                }
            }
        }

        private sealed class Rule
        {
            public Regex Pattern = new Regex("$^", RegexOptions.CultureInvariant);

            public string Facet = string.Empty;
        }
    }
}
