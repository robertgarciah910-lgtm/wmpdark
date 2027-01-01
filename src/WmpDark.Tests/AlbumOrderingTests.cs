using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace WmpDark.Tests
{
    public class AlbumOrderingTests
    {
        private static LibraryTrack Track(
            string path,
            string title,
            int trackNumber = 0,
            int disc = 0,
            string artist = "Artist")
        {
            return new LibraryTrack
            {
                Path = path,
                Title = title,
                Album = "Album",
                Artist = artist,
                AlbumArtist = artist,
                TrackNumber = trackNumber,
                DiscNumber = disc
            };
        }

        private static string[] Names(IEnumerable<LibraryTrack> tracks) =>
            AlbumOrdering.Order(tracks).Select(track => System.IO.Path.GetFileName(track.Path)!).ToArray();

        [Fact]
        public void DiscFoldersWithoutDiscTagsPlayOneDiscAfterTheOther()
        {
            // A two-disc WAV rip: no disc tag on any file, track numbers restart at 1.
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Songs 4 Worship; Shout to the Lord, Disc 1\01 Zeta.wav", "Zeta", 1),
                Track(@"C:\Music\Songs 4 Worship; Shout to the Lord, Disc 1\02 Alpha.wav", "Alpha", 2),
                Track(@"C:\Music\Songs 4 Worship; Shout to the Lord, Disc 2\01 Beta.wav", "Beta", 1),
                Track(@"C:\Music\Songs 4 Worship; Shout to the Lord, Disc 2\02 Omega.wav", "Omega", 2)
            };

            Assert.Equal(new[]
            {
                "01 Zeta.wav", "02 Alpha.wav", "01 Beta.wav", "02 Omega.wav"
            }, Names(tracks));
        }

        [Fact]
        public void CassetteSidePrefixesKeepAllOfSideAThenAllOfSideB()
        {
            // A cassette rip with tags restarting on side B (or missing altogether).
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\KCTRips\All Nations Worship\A2  Rise Up!.wav", "Rise Up!", 0),
                Track(@"C:\Music\KCTRips\All Nations Worship\B1  People Of All Nations.wav", "People Of All Nations", 0),
                Track(@"C:\Music\KCTRips\All Nations Worship\A1  We Will Stand.wav", "We Will Stand", 0),
                Track(@"C:\Music\KCTRips\All Nations Worship\B2  Here We Are.wav", "Here We Are", 0),
                Track(@"C:\Music\KCTRips\All Nations Worship\A3  We Serve A God.wav", "We Serve A God", 0)
            };

            Assert.Equal(new[]
            {
                "A1  We Will Stand.wav",
                "A2  Rise Up!.wav",
                "A3  We Serve A God.wav",
                "B1  People Of All Nations.wav",
                "B2  Here We Are.wav"
            }, Names(tracks));
        }

        [Fact]
        public void CassetteSidePrefixesWinOverTagsThatRestartOnSideB()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\KCTRips\15 Exitos\A1  Mundo Malo.wav", "Mundo Malo", 1),
                Track(@"C:\Music\KCTRips\15 Exitos\A2  Peticion.wav", "Peticion", 2),
                Track(@"C:\Music\KCTRips\15 Exitos\B1  Con Cristo.wav", "Con Cristo", 1),
                Track(@"C:\Music\KCTRips\15 Exitos\B2  Viene Un Dia.wav", "Viene Un Dia", 2)
            };

            Assert.Equal(new[]
            {
                "A1  Mundo Malo.wav", "A2  Peticion.wav",
                "B1  Con Cristo.wav", "B2  Viene Un Dia.wav"
            }, Names(tracks));
        }

        [Fact]
        public void FilenameSequenceWinsWhenTrackTagsRestartMidAlbum()
        {
            // The tagger numbered the second half of these rips from 1 again, while the
            // file names keep the real 01..10 sequence.
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\KCTRips\Danny Berrios - Un Canto\06 Oye Diablo.wav", "Oye Diablo", 1),
                Track(@"C:\Music\KCTRips\Danny Berrios - Un Canto\01 Tomando de la Fuente.wav", "Tomando de la Fuente", 1),
                Track(@"C:\Music\KCTRips\Danny Berrios - Un Canto\07 Un Canto Para Ti.wav", "Un Canto Para Ti", 2),
                Track(@"C:\Music\KCTRips\Danny Berrios - Un Canto\02 Soldado de Jesus.wav", "Soldado de Jesus", 2),
                Track(@"C:\Music\KCTRips\Danny Berrios - Un Canto\03 Resucitare.wav", "Resucitare", 3)
            };

            Assert.Equal(new[]
            {
                "01 Tomando de la Fuente.wav",
                "02 Soldado de Jesus.wav",
                "03 Resucitare.wav",
                "06 Oye Diablo.wav",
                "07 Un Canto Para Ti.wav"
            }, Names(tracks));
        }

        [Fact]
        public void SplitArtistFolderGroupsEachPerformersSequenceTogether()
        {
            // Two performers share one folder and both number their tracks 01..03.
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Pistas, Vol. 2\01 Danny Berrios - Morir para el Mundo.wav", "Morir para el Mundo", 1, 1, "Danny Berríos"),
                Track(@"C:\Music\Pistas, Vol. 2\01 Marcos Vidal - Quien Soy Yo.wav", "Quien Soy Yo", 1, 1, "Marcos Vidal"),
                Track(@"C:\Music\Pistas, Vol. 2\02 Marcos Vidal - Quien Ira.wav", "Quien Ira", 2, 1, "Marcos Vidal"),
                Track(@"C:\Music\Pistas, Vol. 2\02 Danny Berrios - Mi Corona.wav", "Mi Corona", 2, 1, "Danny Berríos"),
                Track(@"C:\Music\Pistas, Vol. 2\03 Danny Berrios - Gloria a Dios.wav", "Gloria a Dios", 3, 1, "Danny Berríos"),
                Track(@"C:\Music\Pistas, Vol. 2\03 Marcos Vidal - Anclado en la Colina.wav", "Anclado en la Colina", 3, 1, "Marcos Vidal")
            };

            Assert.Equal(new[]
            {
                "01 Danny Berrios - Morir para el Mundo.wav",
                "02 Danny Berrios - Mi Corona.wav",
                "03 Danny Berrios - Gloria a Dios.wav",
                "01 Marcos Vidal - Quien Soy Yo.wav",
                "02 Marcos Vidal - Quien Ira.wav",
                "03 Marcos Vidal - Anclado en la Colina.wav"
            }, Names(tracks));
        }

        [Fact]
        public void DuplicateTrackNumberOfOnePerformerStaysInPlace()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Incienso\03 En Tu Paz.wav", "En Tu Paz", 3),
                Track(@"C:\Music\Incienso\04 Unknown Artist - Tu Incomparable Amor.wav", "Tu Incomparable Amor", 4),
                Track(@"C:\Music\Incienso\01 Canten.wav", "Canten", 1),
                Track(@"C:\Music\Incienso\04  - Tu Incomparable Amor.wav", "Tu Incomparable Amor", 4),
                Track(@"C:\Music\Incienso\02 Alabare.wav", "Alabare", 2)
            };

            Assert.Equal(new[]
            {
                "01 Canten.wav",
                "02 Alabare.wav",
                "03 En Tu Paz.wav",
                "04  - Tu Incomparable Amor.wav",
                "04 Unknown Artist - Tu Incomparable Amor.wav"
            }, Names(tracks));
        }

        [Fact]
        public void ExplicitDiscNumbersOrderMultiDiscAlbums()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Live\02.wav", "Second of disc two", 2, 2),
                Track(@"C:\Music\Live\02 Disc1.wav", "Second of disc one", 2, 1),
                Track(@"C:\Music\Live\01.wav", "First of disc two", 1, 2),
                Track(@"C:\Music\Live\01 Disc1.wav", "First of disc one", 1, 1)
            };

            Assert.Equal(new[]
            {
                "01 Disc1.wav", "02 Disc1.wav", "01.wav", "02.wav"
            }, Names(tracks));
        }

        [Fact]
        public void MissingTrackNumbersFallBackToLeadingFileNameNumbers()
        {
            var tracks = new List<LibraryTrack>
            {
                Track(@"C:\Music\Rip\10 Tenth.wav", "Tenth", 0),
                Track(@"C:\Music\Rip\02 Second.wav", "Second", 0),
                Track(@"C:\Music\Rip\01 First.wav", "First", 0)
            };

            Assert.Equal(new[] { "01 First.wav", "02 Second.wav", "10 Tenth.wav" }, Names(tracks));
        }
    }
}
