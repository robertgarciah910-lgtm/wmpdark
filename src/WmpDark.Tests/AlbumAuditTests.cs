using System;
using System.Collections.Generic;
using System.Linq;
using WmpDark;
using WmpDark.Metadata;
using Xunit;

namespace WmpDark.Tests
{
    /// <summary>
    /// The album check must group the library the same way the album view does, link albums
    /// that are versions of each other, and keep its cache honest.
    /// </summary>
    public sealed class AlbumAuditTests
    {
        private static LibraryTrack Track(string path, string album, string title,
            string albumArtist = "Marcos Witt", int track = 1)
        {
            return new LibraryTrack
            {
                Path = path,
                Album = album,
                AlbumArtist = albumArtist,
                Artist = albumArtist,
                Title = title,
                TrackNumber = track,
                Duration = 200
            };
        }

        private static AlbumSnapshot Album(string album, params string[] songs)
        {
            var tracks = songs
                .Select((song, index) => Track("C:\\music\\" + album + "\\" + (index + 1) + ".wav",
                    album, song))
                .ToList();

            return AlbumAudit.Snapshot(tracks).Single();
        }

        [Fact]
        public void SnapshotGroupsTracksByAlbumAndKeepsTheArtist()
        {
            List<AlbumSnapshot> albums = AlbumAudit.Snapshot(new[]
            {
                Track("C:\\music\\Uno\\01.wav", "Uno", "Primera"),
                Track("C:\\music\\Uno\\02.wav", "Uno", "Segunda", track: 2),
                Track("C:\\music\\Dos\\01.wav", "Dos", "Otra")
            });

            Assert.Equal(2, albums.Count);

            AlbumSnapshot first = albums.Single(album => album.Title == "Uno");
            Assert.Equal(2, first.TrackCount);
            Assert.Equal("Marcos Witt", first.Artist);
            Assert.Contains("primera", first.Songs);
        }

        [Fact]
        public void FingerprintChangesWhenTheSongsChange()
        {
            AlbumSnapshot before = Album("Uno", "Primera", "Segunda", "Tercera");
            AlbumSnapshot same = Album("Uno", "Primera", "Segunda", "Tercera");
            AlbumSnapshot after = Album("Uno", "Primera", "Segunda", "Otra");

            Assert.Equal(before.Fingerprint, same.Fingerprint);
            Assert.NotEqual(before.Fingerprint, after.Fingerprint);
        }

        [Fact]
        public void AlbumsThatShareMostSongsAreLinkedAsVersions()
        {
            AlbumSnapshot live = Album("Conmemorativo (En Vivo)",
                "Canción Uno", "Canción Dos", "Canción Tres", "Canción Cuatro");
            AlbumSnapshot extended = Album("Conmemorativo (Versión Extendida)",
                "Canción Uno", "Canción Dos", "Canción Tres", "Canción Cuatro", "Canción Cinco");

            Dictionary<string, List<string>> versions = AlbumAudit.FindVersions(new[] { live, extended });

            Assert.Contains("Conmemorativo (Versión Extendida)", versions[live.Key]);
            Assert.Contains("Conmemorativo (En Vivo)", versions[extended.Key]);
        }

        [Fact]
        public void DifferentArtistsAreNeverVersions()
        {
            AlbumSnapshot one = Album("Grandes Éxitos",
                "Canción Uno", "Canción Dos", "Canción Tres", "Canción Cuatro");
            AlbumSnapshot two = Album("Grandes Éxitos",
                "Canción Uno", "Canción Dos", "Canción Tres", "Canción Cuatro");

            var other = new AlbumSnapshot
            {
                Key = two.Key + "-other",
                Title = two.Title,
                Artist = "Otro Artista",
                Tracks = two.Tracks,
                Songs = two.Songs
            };

            Dictionary<string, List<string>> versions = AlbumAudit.FindVersions(new[] { one, other });

            Assert.Empty(versions);
        }

        [Fact]
        public void OneSharedSongIsNotAVersion()
        {
            AlbumSnapshot one = Album("Uno", "Canción Uno", "Canción Dos", "Canción Tres");
            AlbumSnapshot two = Album("Dos", "Canción Uno", "Otra", "Y Otra");

            Assert.Empty(AlbumAudit.FindVersions(new[] { one, two }));
        }

        [Theory]
        [InlineData(0.95, AlbumAuditState.Verified)]
        [InlineData(0.85, AlbumAuditState.Verified)]
        [InlineData(0.70, AlbumAuditState.Probable)]
        [InlineData(0.62, AlbumAuditState.Probable)]
        [InlineData(0.40, AlbumAuditState.Unmatched)]
        [InlineData(0.0, AlbumAuditState.Unmatched)]
        public void ClassifyUsesTheDocumentedThresholds(double score, AlbumAuditState expected)
        {
            Assert.Equal(expected, AlbumAudit.Classify(score));
        }

        [Fact]
        public void CacheEntryIsFreshOnlyForTheSameAlbumWithinThirtyDays()
        {
            DateTime now = DateTime.UtcNow;
            var entry = new AlbumAuditEntry
            {
                Fingerprint = "abc",
                CheckedTicks = now.AddDays(-3).Ticks
            };

            Assert.True(AlbumAudit.IsFresh(entry, "abc", now));
            Assert.False(AlbumAudit.IsFresh(entry, "def", now));

            entry.CheckedTicks = now.AddDays(-31).Ticks;
            Assert.False(AlbumAudit.IsFresh(entry, "abc", now));
        }

        [Fact]
        public void EntrySummaryNamesTheBestCandidate()
        {
            var entry = new AlbumAuditEntry
            {
                Title = "A sus pies",
                Artist = "Jesús Adrián Romero",
                TrackCount = 12,
                State = AlbumAuditState.Verified,
                Candidates = new List<AlbumCandidate>
                {
                    new AlbumCandidate
                    {
                        Provider = "MusicBrainz",
                        Title = "A sus pies",
                        Artist = "Jesús Adrián Romero",
                        Year = "2004",
                        TrackCount = 12,
                        Score = 1.0
                    }
                }
            };

            Assert.Equal("Verified", entry.StatusText);
            Assert.Contains("MusicBrainz", entry.Detail);
            Assert.Contains("A sus pies", entry.CandidateText);
        }
    }
}
