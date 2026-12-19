using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace WmpDark.Tests
{
    /// <summary>
    /// Album grouping must never key off the track artist: a compilation is one album with
    /// several performers, whatever the tags or the folder layout say.
    /// </summary>
    public class AlbumGroupingTests
    {
        private static LibraryTrack Track(
            string path,
            string album,
            string artist,
            string albumArtist = "",
            int disc = 0,
            bool compilation = false)
        {
            return new LibraryTrack
            {
                Path = path,
                Album = album,
                Artist = artist,
                AlbumArtist = albumArtist,
                DiscNumber = disc,
                Compilation = compilation
            };
        }

        [Fact]
        public void ThreeTrackArtistsWithoutAlbumArtistAreOneVariousArtistsAlbum()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Varios\Praise\01.wav", "Praise & Worship", "Artist A"),
                Track(@"C:\Music\Varios\Praise\02.wav", "Praise & Worship", "Artist B"),
                Track(@"C:\Music\Varios\Praise\03.wav", "Praise & Worship", "Artist C")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
            Assert.Equal(Loc.T("Various artists"), AlbumGrouping.DisplayArtist(tracks));
        }

        [Fact]
        public void AlbumArtistWinsAndShowsOnTheAlbum()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\VA\Hymns\01.wav", "Hymns", "Artist A", "Hillsong"),
                Track(@"C:\Music\VA\Hymns\02.wav", "Hymns", "Artist B", "Hillsong")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
            Assert.Equal("Hillsong", AlbumGrouping.DisplayArtist(tracks));
        }

        [Fact]
        public void OnePerformerIsShownAsThatPerformer()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Witt\Vivo\01.wav", "Vivo Para Cristo", "Marcos Witt"),
                Track(@"C:\Music\Witt\Vivo\02.wav", "Vivo Para Cristo", "Marcos Witt")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
            Assert.Equal("Marcos Witt", AlbumGrouping.DisplayArtist(tracks));
        }

        [Fact]
        public void DiscFoldersOfOneAlbumMergeEvenWithNoAlbumArtist()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Song 4 Worship\Glorificate\Disc 1\01.wav", "Glorificate", "Artist A", disc: 1),
                Track(@"C:\Music\Song 4 Worship\Glorificate\Disc 2\01.wav", "Glorificate", "Artist B", disc: 2),
                Track(@"C:\Music\Song 4 Worship\Glorificate\Disc 2\02.wav", "Glorificate", "Artist C", disc: 2)
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
            Assert.Equal(Loc.T("Various artists"), AlbumGrouping.DisplayArtist(tracks));
        }

        [Fact]
        public void CdAndDiscoFoldersAreDiscContainersToo()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Live\CD 1\01.wav", "Live", "Artist A"),
                Track(@"C:\Music\Live\Disco 2\01.wav", "Live", "Artist B")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
        }

        [Fact]
        public void DiscFoldersWithDifferentTagTitlesStillMakeOneAlbum()
        {
            // The Glorificate rip: the discs are folders named after the release plus the disc
            // number, and their tag titles disagree ("Songs" / "Song"), so only the release
            // folder joins them.
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Song 4 Worship\Glorificate\Song 4 Worship en Español; Glorificate, Disc 1\01.wav",
                    "Songs 4 Worship en Español; Glorificate, Disc 1", "Artist A", "Various Artists", disc: 1),
                Track(@"C:\Music\Song 4 Worship\Glorificate\Song 4 Worship en Español; Glorificate, Disc 2\01.wav",
                    "Song 4 Worship en Español; Glorificate, Disc 2", "Artist B", "Various Artists", disc: 2)
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
            Assert.Equal("Glorificate", AlbumGrouping.AlbumTitle(tracks[0]));
            Assert.Contains("disc titles differ", string.Join(" ", AlbumGrouping.FindDiscSuffixSplits(tracks)));
        }

        [Fact]
        public void NestedDiscFoldersOfOneSetMerge()
        {
            // The Glorificate rip nests the disc folder inside a folder of the same name.
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Set\Glorificate\Glorificate, Disc 1\Glorificate, Disc 1\01.wav", "Glorifícate - Disc 1", "Artist A"),
                Track(@"C:\Music\Set\Glorificate\Glorificate, Disc 2\Glorificate, Disc 2\01.wav", "Glorificate, Disc 2", "Artist B")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
            Assert.Equal("Glorificate", AlbumGrouping.AlbumTitle(tracks[0]));
        }

        [Fact]
        public void DiscFolderNamedAfterTheReleaseIsStillADiscContainer()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\The Album\The Album, Disc 1\01.wav", "The Album, Disc 1", "Artist A"),
                Track(@"C:\Music\The Album\The Album, Disc 2\01.wav", "The Album, Disc 2", "Artist B")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
            Assert.Equal("The Album", AlbumGrouping.AlbumTitle(tracks[0]));
        }

        [Fact]
        public void DiscNumbersInTheTagsDoNotSplitTheAlbum()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Set\Album\01.wav", "Album", "Artist A", disc: 1),
                Track(@"C:\Music\Set\Album\02.wav", "Album", "Artist A", disc: 2)
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
        }

        [Fact]
        public void CompilationFlagMakesOnePerformerVariousArtists()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Mix\Mix\01.wav", "Mix", "Artist A", compilation: true),
                Track(@"C:\Music\Mix\Mix\02.wav", "Mix", "Artist A", compilation: true)
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
            Assert.Equal(Loc.T("Various artists"), AlbumGrouping.DisplayArtist(tracks));
        }

        [Fact]
        public void TitlesDifferingOnlyInCaseAccentsSpacingApostrophesOrDashesMerge()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\A\01.wav", "World’s Best  Praise — Worship", "Artist A"),
                Track(@"C:\Music\A\02.wav", "world's best praise - worship", "Artist B"),
                Track(@"C:\Music\A\03.wav", "WORLD'S BEST PRAISE - WORSHIP", "Artist C"),
                Track(@"C:\Music\A\04.wav", "World's Best Praise – Worship", "Artist D")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
        }

        [Fact]
        public void AccentedTitlesFoldToTheSameKey()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\M\01.wav", "Música Cristiana 3", "Artist A"),
                Track(@"C:\Music\M\02.wav", "Musica Cristiana 3", "Artist B")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
        }

        [Fact]
        public void SameTitleInDifferentFoldersWithoutAlbumArtistStaysTwoAlbums()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Artist A\Greates Hits\01.wav", "Greatest Hits", "Artist A"),
                Track(@"C:\Music\Artist B\Greatest Hits\01.wav", "Greatest Hits", "Artist B")
            };

            Assert.Equal(2, tracks.Select(track => track.AlbumKey).Distinct().Count());
        }

        [Fact]
        public void DiscSuffixTitlesInOneReleaseFolderStayOneAlbumAndAreReported()
        {
            // A single folder is one rip however its files spell the album; the disagreeing
            // titles are still reported so the tags can be fixed.
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Set\Album\01.wav", "Album, Disc 1", "Artist A"),
                Track(@"C:\Music\Set\Album\02.wav", "Album, Disc 2", "Artist B")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));

            List<string> splits = AlbumGrouping.FindDiscSuffixSplits(tracks);
            Assert.Single(splits);
            Assert.Contains("Disc 1", splits[0]);
            Assert.Contains("Disc 2", splits[0]);
        }

        [Fact]
        public void PartlyMissingAlbumArtistInOneReleaseFolderIsOneAlbum()
        {
            // Altisimo Senor, Admirable, God Is Able, Marvelous Things, Justo Almario and
            // No Hay Nadie Como Tú: four tracks tagged with the album artist, the rest not.
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Rips\Altisimo Senor\01.wav", "Altisimo Senor", "Torre Fuerte"),
                Track(@"C:\Music\Rips\Altisimo Senor\05.wav", "Altisimo Senor", "Torre Fuerte", "Torre Fuerte"),
                Track(@"C:\Music\Rips\Altisimo Senor\09.wav", "Altisimo Senor", "Torre Fuerte", "Torre Fuerte")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
            Assert.Equal("Torre Fuerte", AlbumGrouping.DisplayArtist(tracks));
        }

        [Fact]
        public void TrackNumbersGluedToTheAlbumArtistDoNotSplitTheRelease()
        {
            // Paulino Bernal - El Maestro: tracks 05 and 08 are tagged "05. Paulino Bernal"
            // and "08. Paulino Bernal", which used to leave them out of the album.
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\WAVs\Paulino Bernal - El Maestro (2007)\01. Idalia.wav", "El Maestro", "Paulino Bernal"),
                Track(@"C:\Music\WAVs\Paulino Bernal - El Maestro (2007)\05. Choo Choo Train.wav", "El Maestro", "Paulino Bernal", "05. Paulino Bernal"),
                Track(@"C:\Music\WAVs\Paulino Bernal - El Maestro (2007)\08. Dolly.wav", "El Maestro", "Paulino Bernal", "08. Paulino Bernal")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
            Assert.Equal("Paulino Bernal", AlbumGrouping.DisplayArtist(tracks));
        }

        [Fact]
        public void BrokenlyEncodedAlbumArtistInOneReleaseFolderIsOneAlbum()
        {
            // Con Manos Vacías: one file's album artist reads "JesÃºs AdriÃ¡n Romero".
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Rips\Con Manos Vacías\01.wav", "Con Manos Vacías", "Jesús Adrián Romero", "Jesús Adrián Romero"),
                Track(@"C:\Music\Rips\Con Manos Vacías\08.wav", "Con Manos Vacías", "Jesús Adrián Romero", "JesÃºs AdriÃ¡n Romero")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
            Assert.Equal("Jesús Adrián Romero", AlbumGrouping.DisplayArtist(tracks));
        }

        [Fact]
        public void AlbumTitleMissingAnArtistPrefixOnOneTrackKeepsTheCommonTitle()
        {
            // Paulino Bernal Jr. - Sinceramente: eleven files prefix the artist, one does not.
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\WAVs\Paulino Bernal Jr. - Sinceramente\01.wav", "Paulino Bernal Jr. - Sinceramente", "Paulino Bernal Jr."),
                Track(@"C:\Music\WAVs\Paulino Bernal Jr. - Sinceramente\02.wav", "Paulino Bernal Jr. - Sinceramente", "Paulino Bernal Jr."),
                Track(@"C:\Music\WAVs\Paulino Bernal Jr. - Sinceramente\03.wav", "Sinceramente", "Paulino Bernal Jr.")
            };

            Assert.Single(tracks.GroupBy(track => track.AlbumKey));
            Assert.Equal("Paulino Bernal Jr. - Sinceramente", AlbumGrouping.AlbumTitle(tracks));
        }

        [Fact]
        public void TwoReleaseFoldersStayTwoAlbumsEvenWithTheSameAlbumArtist()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Rips\Con Manos Vacías\01.wav", "Con Manos Vacías", "Artist A", "The Choir"),
                Track(@"C:\Music\Rips\Con Manos Vacías (1)\01.wav", "Con Manos Vacías", "Artist B", "The Choir")
            };

            Assert.Equal(2, tracks.Select(track => track.AlbumKey).Distinct().Count());
        }

        [Fact]
        public void LooseFilesInAContainerFolderStillGroupByAlbumArtist()
        {
            // Files dropped straight into "CD Rips" have no release folder to go by.
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\CD Rips\01.wav", "Hymns", "Artist A", "Hillsong"),
                Track(@"C:\Music\CD Rips\02.wav", "Hymns", "Artist B")
            };

            Assert.Equal(2, tracks.Select(track => track.AlbumKey).Distinct().Count());
        }
    }
}
