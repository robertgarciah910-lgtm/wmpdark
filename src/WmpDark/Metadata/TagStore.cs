using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TagLib;

namespace WmpDark.Metadata
{
    /// <summary>Fields read from a file's tags, for the editor.</summary>
    public sealed class TagSnapshot
    {
        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string AlbumArtist { get; set; } = string.Empty;
        public string Album { get; set; } = string.Empty;
        public string Composer { get; set; } = string.Empty;
        public string ParentalRating { get; set; } = string.Empty;
        public string Genre { get; set; } = string.Empty;
        public string Year { get; set; } = string.Empty;
        public string Track { get; set; } = string.Empty;
        public string Disc { get; set; } = string.Empty;
        public double Duration { get; set; }
        public bool HasCover { get; set; }

        /// <summary>Tag formats physically present, e.g. "ID3v2.3+ID3v1".</summary>
        public string Formats { get; set; } = string.Empty;

        /// <summary>Album value per tag format, so ID3v1/ID3v2 conflicts are visible.</summary>
        public string TagAlbums { get; set; } = string.Empty;

        /// <summary>TCMP / COMPILATION / cpil / WM-IsCompilation, whichever the format carries.</summary>
        public bool Compilation { get; set; }

        public string Error { get; set; } = string.Empty;
    }

    /// <summary>
    /// Reads and writes tags through TagLib#, which understands ID3, Vorbis comments,
    /// MP4 atoms and WAV chunks. The WMP control remains the playback engine, but it has
    /// no reliable tag *writer* through IDispatch, so this fills that gap.
    /// </summary>
    internal static class TagStore
    {
        public static TagSnapshot Read(string path)
        {
            var snapshot = new TagSnapshot();

            try
            {
                using var file = TagLib.File.Create(path);
                var tag = file.Tag;

                snapshot.Title = tag.Title ?? string.Empty;
                snapshot.Artist = tag.FirstPerformer ?? tag.FirstAlbumArtist ?? string.Empty;
                snapshot.AlbumArtist = tag.FirstAlbumArtist ?? string.Empty;
                snapshot.Album = tag.Album ?? string.Empty;
                snapshot.Composer = tag.Composers.FirstOrDefault() ?? string.Empty;
                snapshot.ParentalRating = ReadParentalRating(file);
                snapshot.Genre = tag.FirstGenre ?? string.Empty;
                snapshot.Year = tag.Year > 0 ? tag.Year.ToString() : string.Empty;
                snapshot.Track = tag.Track.ToString();
                snapshot.Disc = tag.Disc.ToString();
                snapshot.Duration = file.Properties.Duration.TotalSeconds;
                snapshot.HasCover = tag.Pictures.Length > 0;
                snapshot.Formats = DescribeFormats(file);

                var albums = new StringBuilder();
                snapshot.Compilation = ReadCompilation(file, albums);
                snapshot.TagAlbums = albums.ToString();
            }
            catch (Exception ex)
            {
                snapshot.Error = ex.Message;
            }

            return snapshot;
        }

        /// <summary>
        /// The Parental rating column, read from the advisory the file itself carries:
        /// the ID3v2 TXXX/ITUNESADVISORY frame (mp3, and wav files with an ID3 chunk) or the
        /// Vorbis comment of the same name (flac). 1 is Explicit, 2 is Clean; anything else
        /// and files without the tag stay empty, as WMP's column does.
        /// </summary>
        private static string ReadParentalRating(TagLib.File file)
        {
            if (file.GetTag(TagTypes.Id3v2) is TagLib.Id3v2.Tag id3)
            {
                foreach (TagLib.Id3v2.UserTextInformationFrame frame
                         in id3.GetFrames<TagLib.Id3v2.UserTextInformationFrame>())
                {
                    if (!string.Equals(frame.Description, "ITUNESADVISORY", StringComparison.OrdinalIgnoreCase)
                        || frame.Text.Length == 0)
                    {
                        continue;
                    }

                    return DescribeAdvisory(frame.Text[0]);
                }
            }

            if (file.GetTag(TagTypes.Xiph) is TagLib.Ogg.XiphComment xiph)
            {
                string[] values = xiph.GetField("ITUNESADVISORY");
                if (values.Length > 0)
                {
                    return DescribeAdvisory(values[0]);
                }
            }

            return string.Empty;
        }

        private static string DescribeAdvisory(string value) => value.Trim() switch
        {
            "1" => "Explicit",
            "2" => "Clean",
            _ => string.Empty
        };

        /// <summary>
        /// Applies a candidate to the file. Cover art is embedded and, when requested, also
        /// saved as Folder.jpg so this app's folder-art lookup keeps working.
        /// </summary>
        public static async Task<string> ApplyAsync(
            string path,
            TagCandidate candidate,
            bool saveCoverFile,
            CancellationToken token)
        {
            byte[]? cover = null;
            string mime = "image/jpeg";

            if (!string.IsNullOrWhiteSpace(candidate.CoverUrl))
            {
                cover = await DownloadAsync(candidate.CoverUrl, token);
                if (cover is not null)
                {
                    mime = GuessMime(cover);
                }
            }

            try
            {
                using var file = TagLib.File.Create(path);
                var tag = file.Tag;

                if (!string.IsNullOrWhiteSpace(candidate.Title)) tag.Title = candidate.Title;
                if (!string.IsNullOrWhiteSpace(candidate.Artist))
                {
                    tag.Performers = new[] { candidate.Artist };
                }

                if (!string.IsNullOrWhiteSpace(candidate.AlbumArtist))
                {
                    tag.AlbumArtists = new[] { candidate.AlbumArtist };
                }

                if (!string.IsNullOrWhiteSpace(candidate.Album)) tag.Album = candidate.Album;
                if (!string.IsNullOrWhiteSpace(candidate.Genre)) tag.Genres = new[] { candidate.Genre };

                if (ushort.TryParse(candidate.Year, out ushort year) && year > 0)
                {
                    tag.Year = year;
                }

                if (ushort.TryParse(candidate.Track, out ushort track) && track > 0)
                {
                    tag.Track = track;
                }

                if (ushort.TryParse(candidate.Disc, out ushort disc) && disc > 0)
                {
                    tag.Disc = disc;
                }

                if (cover is not null)
                {
                    tag.Pictures = new IPicture[]
                    {
                        new Picture(new ByteVector(cover))
                        {
                            Type = PictureType.FrontCover,
                            MimeType = mime,
                            Description = "Cover"
                        }
                    };
                }

                file.Save();

                if (saveCoverFile && cover is not null)
                {
                    string? folder = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(folder))
                    {
                        string target = Path.Combine(folder, "Folder.jpg");
                        try
                        {
                            System.IO.File.WriteAllBytes(target, cover);
                            Artwork.Clear();
                        }
                        catch (Exception)
                        {
                            // A read-only folder only costs us the folder cover.
                        }
                    }
                }

                return string.Empty;
            }
            catch (Exception ex) when (FolderAccess.IsBlocked(ex, path))
            {
                // Access denied here is Windows' controlled folder access, not a broken file:
                // say so once, in words the toolbar can turn into a fix.
                return FolderAccess.Blocked;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        /// <summary>The single-format flags worth reporting; <c>TagTypes</c> is a bit mask.</summary>
        private static readonly TagTypes[] TagBlocks =
        {
            TagTypes.Id3v2, TagTypes.Id3v1, TagTypes.Ape, TagTypes.Apple,
            TagTypes.Xiph, TagTypes.Asf, TagTypes.RiffInfo, TagTypes.MovieId, TagTypes.DivX
        };

        /// <summary>Names of the tag blocks the file really carries, per format.</summary>
        private static string DescribeFormats(TagLib.File file)
        {
            var names = new List<string>();

            foreach (TagTypes type in TagBlocks)
            {
                if ((file.TagTypes & type) == 0)
                {
                    continue;
                }

                switch (type)
                {
                    case TagTypes.Id3v2:
                        names.Add(file.GetTag(type) is TagLib.Id3v2.Tag id3
                            ? "ID3v2." + id3.Version
                            : "ID3v2");
                        break;

                    case TagTypes.Id3v1: names.Add("ID3v1"); break;
                    case TagTypes.Ape: names.Add("APE"); break;
                    case TagTypes.Apple: names.Add("MP4"); break;
                    case TagTypes.Xiph: names.Add("Vorbis"); break;
                    case TagTypes.Asf: names.Add("WMA/ASF"); break;
                    case TagTypes.RiffInfo: names.Add("RIFF"); break;
                    default: names.Add(type.ToString()); break;
                }
            }

            return names.Count == 0 ? "none" : string.Join("+", names);
        }

        /// <summary>
        /// Reads the compilation flag from every tag block the file has, and collects the
        /// album each block reports so a conflicting ID3v1 can be spotted next to ID3v2.
        /// </summary>
        private static bool ReadCompilation(TagLib.File file, StringBuilder albums)
        {
            bool compilation = false;

            foreach (TagTypes type in TagBlocks)
            {
                if ((file.TagTypes & type) == 0)
                {
                    continue;
                }

                Tag? tag = file.GetTag(type);
                if (tag is null)
                {
                    continue;
                }

                bool? flag = null;

                try
                {
                    switch (tag)
                    {
                        case TagLib.Id3v2.Tag id3:
                            flag = id3.IsCompilation;
                            break;

                        case TagLib.Mpeg4.AppleTag apple:
                            flag = apple.IsCompilation;
                            break;

                        case TagLib.Ogg.XiphComment xiph:
                            flag = xiph.IsCompilation;
                            break;

                        case TagLib.Ape.Tag ape:
                            TagLib.Ape.Item? item = ape.GetItem("COMPILATION");
                            if (item is not null)
                            {
                                flag = IsTrue(item.ToStringArray().FirstOrDefault());
                            }

                            break;

                        case TagLib.Asf.Tag asf:
                            string value = asf.GetDescriptorString(
                                new[] { "WM/IsCompilation", "WM/PartOfCompilation" }) ?? string.Empty;

                            if (value.Length > 0)
                            {
                                flag = IsTrue(value);
                            }

                            break;
                    }
                }
                catch (Exception)
                {
                    // A malformed block only costs us its flag.
                }

                if (flag == true)
                {
                    compilation = true;
                }

                if (!string.IsNullOrWhiteSpace(tag.Album))
                {
                    if (albums.Length > 0)
                    {
                        albums.Append(" ; ");
                    }

                    albums.Append(type).Append("='").Append(tag.Album.Trim()).Append('\'');
                }
            }

            return compilation;
        }

        private static bool IsTrue(string? value)
        {
            string text = (value ?? string.Empty).Trim();

            return text == "1"
                   || text.Equals("true", StringComparison.OrdinalIgnoreCase)
                   || text.Equals("yes", StringComparison.OrdinalIgnoreCase)
                   || text.Equals("y", StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<byte[]?> DownloadAsync(string url, CancellationToken token)
        {
            if (!MetadataMode.AllowsLookup)
            {
                return null;
            }

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("User-Agent", "WmpDark/2.0 (cover art)");

                using HttpResponseMessage response = await MetadataHttp.Client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, token);

                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                byte[] bytes = await response.Content.ReadAsByteArrayAsync(token);
                return bytes.Length is > 512 and < 12_000_000 ? bytes : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string GuessMime(byte[] data)
        {
            if (data.Length > 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
            {
                return "image/png";
            }

            if (data.Length > 2 && data[0] == 0xFF && data[1] == 0xD8)
            {
                return "image/jpeg";
            }

            return "image/jpeg";
        }

        /// <summary>Best-effort track/disc numbers for the organizer, read straight from the file.</summary>
        public static (int Track, int Disc, int Year) Numbers(string path)
        {
            try
            {
                using var file = TagLib.File.Create(path);
                return ((int)file.Tag.Track, (int)file.Tag.Disc, (int)file.Tag.Year);
            }
            catch (Exception)
            {
                return (0, 0, 0);
            }
        }
    }
}
