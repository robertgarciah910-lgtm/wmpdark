using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace WmpDark.Tools
{
    /// <summary>M3U / M3U8 / WPL playlist reading and writing, the formats WMP itself speaks.</summary>
    internal static class Playlists
    {
        public static void SaveM3u(string path, IEnumerable<Track> tracks, bool utf8)
        {
            var builder = new StringBuilder();
            builder.AppendLine("#EXTM3U");

            foreach (Track track in tracks)
            {
                double seconds = ParseSeconds(track.DurationText);
                string label = string.IsNullOrWhiteSpace(track.Artist)
                    ? track.Title
                    : track.Artist + " - " + track.Title;

                builder.Append("#EXTINF:").Append((int)Math.Round(seconds)).Append(',').AppendLine(label);
                builder.AppendLine(track.Path);
            }

            File.WriteAllText(path, builder.ToString(), utf8 ? new UTF8Encoding(true) : Encoding.UTF8);
        }

        public static void SaveWpl(string path, IEnumerable<Track> tracks, string title)
        {
            var document = new XDocument(
                new XDeclaration("1.0", "UTF-8", null),
                new XElement("smil",
                    new XElement("head",
                        new XElement("meta", new XAttribute("name", "Generator"), new XAttribute("content", "WmpDark")),
                        new XElement("title", title)),
                    new XElement("body",
                        new XElement("seq",
                            tracks.Select(t => new XElement("media", new XAttribute("src", t.Path)))))));

            document.Save(path);
        }

        /// <summary>Reads m3u, m3u8 and wpl and returns absolute paths that still exist.</summary>
        public static List<string> Load(string path)
        {
            string extension = Path.GetExtension(path);

            if (extension.Equals(".wpl", StringComparison.OrdinalIgnoreCase))
            {
                return LoadWpl(path);
            }

            return LoadM3u(path);
        }

        private static List<string> LoadM3u(string path)
        {
            var files = new List<string>();
            string folder = Path.GetDirectoryName(path) ?? string.Empty;

            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
                {
                    continue;
                }

                files.Add(Resolve(folder, line));
            }

            return files.Where(File.Exists).ToList();
        }

        private static List<string> LoadWpl(string path)
        {
            var files = new List<string>();
            string folder = Path.GetDirectoryName(path) ?? string.Empty;

            try
            {
                XDocument document = XDocument.Load(path);
                foreach (XElement media in document.Descendants("media"))
                {
                    string? src = media.Attribute("src")?.Value;
                    if (!string.IsNullOrWhiteSpace(src))
                    {
                        files.Add(Resolve(folder, src));
                    }
                }
            }
            catch (Exception)
            {
                // A malformed playlist simply yields nothing rather than a crash.
            }

            return files.Where(File.Exists).ToList();
        }

        private static string Resolve(string folder, string value)
        {
            try
            {
                if (Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && uri.IsFile)
                {
                    return uri.LocalPath;
                }

                return Path.IsPathRooted(value) ? value : Path.GetFullPath(Path.Combine(folder, value));
            }
            catch (Exception)
            {
                return value;
            }
        }

        private static double ParseSeconds(string text)
        {
            string[] parts = text.Split(':');
            if (parts.Length == 2
                && int.TryParse(parts[0], out int minutes)
                && int.TryParse(parts[1], out int seconds))
            {
                return minutes * 60 + seconds;
            }

            if (parts.Length == 3
                && int.TryParse(parts[0], out int hours)
                && int.TryParse(parts[1], out minutes)
                && int.TryParse(parts[2], out seconds))
            {
                return hours * 3600 + minutes * 60 + seconds;
            }

            return 0;
        }
    }

    /// <summary>CSV and HTML library reports, matching MediaMonkey's "Create reports".</summary>
    internal static class Reports
    {
        public static void SaveCsv(string path, IEnumerable<LibraryTrack> tracks)
        {
            var builder = new StringBuilder();
            builder.AppendLine("Title,Artist,Album,Genre,Year,Duration,Path");

            foreach (LibraryTrack track in tracks)
            {
                builder.Append(Quote(track.Title)).Append(',')
                    .Append(Quote(track.Artist)).Append(',')
                    .Append(Quote(track.Album)).Append(',')
                    .Append(Quote(track.Genre)).Append(',')
                    .Append(Quote(track.Year)).Append(',')
                    .Append(Quote(track.DurationText)).Append(',')
                    .AppendLine(Quote(track.Path));
            }

            File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
        }

        public static void SaveHtml(string path, IEnumerable<LibraryTrack> tracks, string title)
        {
            var builder = new StringBuilder();
            builder.AppendLine("<!doctype html><meta charset=\"utf-8\"><title>" + Escape(title) + "</title>");
            builder.AppendLine("<style>body{background:#0b0c10;color:#e9ebf2;font:13px Segoe UI,sans-serif;margin:24px}" +
                               "h1{font-size:18px}table{border-collapse:collapse;width:100%}" +
                               "th,td{text-align:left;padding:6px 10px;border-bottom:1px solid #23262f}" +
                               "th{color:#8b91a3;font-weight:600}tr:hover td{background:#1b1e26}</style>");
            builder.AppendLine("<h1>" + Escape(title) + "</h1>");
            builder.AppendLine("<p>" + tracks.Count() + " tracks</p>");
            builder.AppendLine("<table><tr><th>#</th><th>Title</th><th>Artist</th><th>Album</th><th>Genre</th><th>Year</th><th>Time</th></tr>");

            int index = 1;
            foreach (LibraryTrack track in tracks)
            {
                builder.Append("<tr><td>").Append(index++).Append("</td><td>")
                    .Append(Escape(track.Title)).Append("</td><td>")
                    .Append(Escape(track.Artist)).Append("</td><td>")
                    .Append(Escape(track.Album)).Append("</td><td>")
                    .Append(Escape(track.Genre)).Append("</td><td>")
                    .Append(Escape(track.Year)).Append("</td><td>")
                    .Append(Escape(track.DurationText)).AppendLine("</td></tr>");
            }

            builder.AppendLine("</table>");
            File.WriteAllText(path, builder.ToString(), new UTF8Encoding(true));
        }

        private static string Quote(string? value) => "\"" + (value ?? string.Empty).Replace("\"", "\"\"") + "\"";

        private static string Escape(string? value) =>
            (value ?? string.Empty)
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("\"", "&quot;");
    }
}
