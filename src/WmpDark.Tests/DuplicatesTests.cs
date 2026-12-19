using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using WmpDark;
using WmpDark.Tools;
using Xunit;

namespace WmpDark.Tests
{
    /// <summary>
    /// The duplicate finder must not treat one song appearing on two different albums as a
    /// deletable copy: those are usually separate versions (reissue, live disc, instrumentals).
    /// </summary>
    public sealed class DuplicatesTests : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(), "wmpdark-dups-" + Guid.NewGuid().ToString("N"));

        private string Write(string folder, string name, byte fill, int size = 4096)
        {
            string directory = Path.Combine(_root, folder);
            Directory.CreateDirectory(directory);

            string path = Path.Combine(directory, name);
            byte[] bytes = new byte[size];

            for (int i = 0; i < size; i++)
            {
                bytes[i] = (byte)(fill + i);
            }

            File.WriteAllBytes(path, bytes);
            return path;
        }

        private static LibraryTrack Track(string path, string album, double duration = 180,
            string title = "Tu Palabra") =>
            new LibraryTrack
            {
                Path = path,
                Title = title,
                Artist = "Marcos Witt",
                Album = album,
                Duration = duration
            };

        private static DuplicateScanResult Scan(params LibraryTrack[] tracks) =>
            Duplicates.ScanAsync(tracks, null, CancellationToken.None).GetAwaiter().GetResult();

        [Fact]
        public void SameSongOnDifferentAlbumsIsReferenceNotDuplicate()
        {
            LibraryTrack mx = Track(Write("Tu Palabra MX", "01.wav", 1), "Tu Palabra En Vivo (CanZión MX)");
            LibraryTrack tx = Track(Write("Tu Palabra TX", "01.wav", 90), "Tu Palabra En Vivo (CanZión TX)");

            DuplicateScanResult result = Scan(mx, tx);

            Assert.DoesNotContain(result.Groups, group => group.CanDelete);

            DuplicateGroup shared = Assert.Single(result.Groups);
            Assert.False(shared.CanDelete);
            Assert.Equal(2, shared.Files.Count);
            Assert.All(shared.Files, entry => Assert.False(entry.CanDelete));
        }

        [Fact]
        public void SameTagsInsideOneAlbumStayDuplicates()
        {
            LibraryTrack first = Track(Write("Un Album", "01.wav", 1), "Un Album");
            LibraryTrack copy = Track(Write("Un Album", "01 copia.wav", 90), "Un Album");

            DuplicateScanResult result = Scan(first, copy);

            DuplicateGroup group = Assert.Single(result.Groups);
            Assert.True(group.CanDelete);
            Assert.Equal(2, group.Files.Count);
            Assert.All(group.Files, entry => Assert.True(entry.CanDelete));
        }

        [Fact]
        public void IdenticalAudioInsideTwoCopiesOfOneAlbumIsADuplicate()
        {
            LibraryTrack first = Track(Write("Copia A", "01.wav", 7), "Grandes Exitos");
            LibraryTrack copy = Track(Write("Copia B", "01.wav", 7), "Grandes Exitos");

            DuplicateScanResult result = Scan(first, copy);

            DuplicateGroup group = Assert.Single(result.Groups);
            Assert.True(group.CanDelete);
            Assert.Contains("Identical audio", group.Detail);
            Assert.Equal(2, group.Files.Count);
        }

        [Fact]
        public void IdenticalAudioOnDifferentlyTitledAlbumsIsReference()
        {
            LibraryTrack live = Track(Write("25 En Vivo", "01.wav", 7),
                "Marcos Witt - 25 Concierto Conmemorativo (En Vivo) (2011)");
            LibraryTrack extended = Track(Write("25 Extendido", "01.wav", 7),
                "Marcos Witt - 25 Conmemorativo (Version extendida) (2011)");

            DuplicateScanResult result = Scan(live, extended);

            DuplicateGroup group = Assert.Single(result.Groups);
            Assert.False(group.CanDelete);
            Assert.Contains("different versions", group.Detail);
            Assert.All(group.Files, entry => Assert.False(entry.CanDelete));
        }

        [Fact]
        public void RemovableGroupsComeBeforeSharedSongRows()
        {
            LibraryTrack copy = Track(Write("Un Album", "01.wav", 1), "Un Album");
            LibraryTrack original = Track(Write("Un Album", "01 copia.wav", 120), "Un Album");

            LibraryTrack mx = Track(Write("MX", "01.wav", 40), "MX", 200, "Otra Canción");
            LibraryTrack tx = Track(Write("TX", "01.wav", 90), "TX", 200, "Otra Canción");

            DuplicateScanResult result = Scan(copy, original, mx, tx);

            Assert.Equal(2, result.Groups.Count);
            Assert.True(result.Groups[0].CanDelete);
            Assert.False(result.Groups[1].CanDelete);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, true);
            }
            catch (Exception)
            {
                // Temp cleanup only.
            }
        }
    }
}
