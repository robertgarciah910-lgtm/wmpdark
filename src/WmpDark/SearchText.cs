using System;
using System.Globalization;
using System.Text;

namespace WmpDark
{
    /// <summary>
    /// Text matching for the library search box. Case and accents are folded away, so
    /// "En Tí" finds the album tagged "En Ti" and "alabanzas" finds "Alabánzas" — in a
    /// Spanish library the same word is typed with and without its accents.
    /// </summary>
    public static class SearchText
    {
        /// <summary>Lowercase, accent-free form of a value, for comparing against a folded query.</summary>
        public static string Fold(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            string decomposed = value.Normalize(NormalizationForm.FormD);
            var builder = new StringBuilder(decomposed.Length);

            foreach (char c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                {
                    builder.Append(char.ToLowerInvariant(c));
                }
            }

            return builder.ToString();
        }

        /// <summary>True when <paramref name="text"/> holds the already-folded query.</summary>
        public static bool ContainsFolded(string? text, string foldedQuery)
        {
            if (string.IsNullOrEmpty(foldedQuery))
            {
                return true;
            }

            return Fold(text).Contains(foldedQuery, StringComparison.Ordinal);
        }
    }
}
