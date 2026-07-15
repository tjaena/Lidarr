using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.MetadataSource.SkyHook;
using NzbDrone.Core.MetadataSource.SkyHook.Resource;
using NzbDrone.Core.Music;
using NzbDrone.Core.Profiles.Metadata;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.MetadataSource.SkyHook
{
    [TestFixture]
    public class SkyHookProxyFixture : CoreTest<SkyHookProxy>
    {
        private MetadataProfile _metadataProfile;

        [SetUp]
        public void Setup()
        {
            UseRealHttp();

            _metadataProfile = new MetadataProfile
            {
                PrimaryAlbumTypes = new List<ProfilePrimaryAlbumTypeItem>
                {
                    new ProfilePrimaryAlbumTypeItem
                    {
                        PrimaryAlbumType = PrimaryAlbumType.Album,
                        Allowed = true
                    }
                },
                SecondaryAlbumTypes = new List<ProfileSecondaryAlbumTypeItem>
                {
                    new ProfileSecondaryAlbumTypeItem()
                    {
                        SecondaryAlbumType = SecondaryAlbumType.Studio,
                        Allowed = true
                    }
                },
                ReleaseStatuses = new List<ProfileReleaseStatusItem>
                {
                    new ProfileReleaseStatusItem
                    {
                        ReleaseStatus = ReleaseStatus.Official,
                        Allowed = true
                    }
                }
            };

            Mocker.GetMock<IMetadataProfileService>()
                .Setup(s => s.Get(It.IsAny<int>()))
                .Returns(_metadataProfile);

            Mocker.GetMock<IMetadataProfileService>()
                .Setup(s => s.Exists(It.IsAny<int>()))
                .Returns(true);
        }

        public List<AlbumResource> GivenExampleAlbums()
        {
            var result = new List<AlbumResource>();

            foreach (var primaryType in PrimaryAlbumType.All)
            {
                foreach (var secondaryType in SecondaryAlbumType.All)
                {
                    var secondaryTypes = secondaryType.Name == "Studio" ? new List<string>() : new List<string> { secondaryType.Name };
                    foreach (var releaseStatus in ReleaseStatus.All)
                    {
                        var releaseStatuses = new List<string> { releaseStatus.Name };
                        result.Add(new AlbumResource
                        {
                            Type = primaryType.Name,
                            SecondaryTypes = secondaryTypes,
                            ReleaseStatuses = releaseStatuses
                        });
                    }
                }
            }

            return result;
        }

        [TestCase("f59c5520-5f46-4d2c-b2c4-822eabf53419", "Linkin Park")]
        [TestCase("66c662b6-6e2f-4930-8610-912e24c63ed1", "AC/DC")]
        public void should_be_able_to_get_artist_detail(string mbId, string name)
        {
            var details = Subject.GetArtistInfo(mbId, 1);

            ValidateArtist(details);
            ValidateAlbums(details.Albums.Value, true);

            details.Name.Should().Be(name);
        }

        [TestCaseSource(typeof(PrimaryAlbumType), "All")]
        public void should_filter_albums_by_primary_release_type(PrimaryAlbumType type)
        {
            _metadataProfile.PrimaryAlbumTypes = new List<ProfilePrimaryAlbumTypeItem>
            {
                    new ProfilePrimaryAlbumTypeItem
                    {
                        PrimaryAlbumType = type,
                        Allowed = true
                    }
            };

            var albums = GivenExampleAlbums();
            Subject.FilterAlbums(albums, 1).Select(x => x.Type).Distinct()
                   .Should().BeEquivalentTo(new List<string> { type.Name });
        }

        [TestCaseSource(typeof(SecondaryAlbumType), "All")]
        public void should_filter_albums_by_secondary_release_type(SecondaryAlbumType type)
        {
            _metadataProfile.SecondaryAlbumTypes = new List<ProfileSecondaryAlbumTypeItem>
            {
                    new ProfileSecondaryAlbumTypeItem
                    {
                        SecondaryAlbumType = type,
                        Allowed = true
                    }
            };

            var albums = GivenExampleAlbums();
            var filtered = Subject.FilterAlbums(albums, 1);
            TestLogger.Debug(filtered.Count());

            filtered.SelectMany(x => x.SecondaryTypes.Select(SkyHookProxy.MapSecondaryTypes))
                    .Select(x => x.Name)
                    .Distinct()
                    .Should().BeEquivalentTo(type.Name == "Studio" ? new List<string>() : new List<string> { type.Name });
        }

        [TestCase(new[] { "Compilation", "Live", "Audio drama" }, new[] { "Audio drama" }, false)]
        [TestCase(new[] { "Compilation", "Live", "Audio drama" }, new[] { "Compilation", "Live", "Audio drama" }, true)]
        [TestCase(new[] { "Audio drama" }, new[] { "Audio drama" }, true)]
        public void should_only_include_album_if_all_secondary_types_are_allowed(string[] albumSecondaryTypes, string[] allowedSecondaryTypes, bool shouldBeIncluded)
        {
            _metadataProfile.SecondaryAlbumTypes = SecondaryAlbumType.All
                .Select(t => new ProfileSecondaryAlbumTypeItem
                {
                    SecondaryAlbumType = t,
                    Allowed = allowedSecondaryTypes.Contains(t.Name)
                })
                .ToList();

            var album = new AlbumResource
            {
                Type = PrimaryAlbumType.Album.Name,
                SecondaryTypes = albumSecondaryTypes.ToList(),
                ReleaseStatuses = new List<string> { ReleaseStatus.Official.Name }
            };

            Subject.FilterAlbums(new List<AlbumResource> { album }, 1).Should().HaveCount(shouldBeIncluded ? 1 : 0);
        }

        // Realistic broad profile: multiple primary types + multiple secondary types selected together.
        // Verifies the "all secondary types must be allowed" rule doesn't break union-style
        // selections (e.g. wanting both Live and Compilation albums), and only rejects albums
        // carrying an extra secondary tag that wasn't explicitly permitted.
        [TestCase(new[] { "Live" }, true)]
        [TestCase(new[] { "Compilation" }, true)]
        [TestCase(new[] { "Live", "Compilation" }, true)]
        [TestCase(new[] { "Live", "Remix" }, false)]
        [TestCase(new string[] { }, true)]
        public void should_filter_correctly_with_broad_primary_types_and_multiple_secondary_types(string[] albumSecondaryTypes, bool shouldBeIncluded)
        {
            _metadataProfile.PrimaryAlbumTypes = new List<ProfilePrimaryAlbumTypeItem>
            {
                new ProfilePrimaryAlbumTypeItem { PrimaryAlbumType = PrimaryAlbumType.Album, Allowed = true },
                new ProfilePrimaryAlbumTypeItem { PrimaryAlbumType = PrimaryAlbumType.EP, Allowed = true },
                new ProfilePrimaryAlbumTypeItem { PrimaryAlbumType = PrimaryAlbumType.Single, Allowed = true }
            };

            _metadataProfile.SecondaryAlbumTypes = SecondaryAlbumType.All
                .Select(t => new ProfileSecondaryAlbumTypeItem
                {
                    SecondaryAlbumType = t,
                    Allowed = t.Name is "Studio" or "Live" or "Compilation"
                })
                .ToList();

            _metadataProfile.ReleaseStatuses = new List<ProfileReleaseStatusItem>
            {
                new ProfileReleaseStatusItem { ReleaseStatus = ReleaseStatus.Official, Allowed = true },
                new ProfileReleaseStatusItem { ReleaseStatus = ReleaseStatus.Bootleg, Allowed = true }
            };

            var album = new AlbumResource
            {
                Type = PrimaryAlbumType.EP.Name,
                SecondaryTypes = albumSecondaryTypes.ToList(),
                ReleaseStatuses = new List<string> { ReleaseStatus.Official.Name }
            };

            Subject.FilterAlbums(new List<AlbumResource> { album }, 1).Should().HaveCount(shouldBeIncluded ? 1 : 0);
        }

        // A typical "normal music" profile using every attribute type together:
        // Album+EP+Single primary types, Compilation+Live secondary types, Official+Bootleg statuses.
        // Confirms the subset rule composes correctly with all three filter dimensions at once.
        [TestCase("Album", new[] { "Live" }, "Bootleg", true)]
        [TestCase("EP", new[] { "Compilation", "Live" }, "Official", true)]
        [TestCase("Single", new string[] { }, "Official", false)] // "Studio" (no secondary type) not allowed in this profile
        [TestCase("Broadcast", new[] { "Live" }, "Official", false)] // primary type not allowed
        [TestCase("Album", new[] { "Live", "Remix" }, "Official", false)] // Remix not allowed
        [TestCase("Album", new[] { "Live" }, "Promotion", false)] // status not allowed
        public void should_filter_correctly_for_a_typical_music_profile_across_all_dimensions(string primaryType, string[] secondaryTypes, string releaseStatus, bool shouldBeIncluded)
        {
            _metadataProfile.PrimaryAlbumTypes = new List<ProfilePrimaryAlbumTypeItem>
            {
                new ProfilePrimaryAlbumTypeItem { PrimaryAlbumType = PrimaryAlbumType.Album, Allowed = true },
                new ProfilePrimaryAlbumTypeItem { PrimaryAlbumType = PrimaryAlbumType.EP, Allowed = true },
                new ProfilePrimaryAlbumTypeItem { PrimaryAlbumType = PrimaryAlbumType.Single, Allowed = true }
            };

            _metadataProfile.SecondaryAlbumTypes = SecondaryAlbumType.All
                .Select(t => new ProfileSecondaryAlbumTypeItem
                {
                    SecondaryAlbumType = t,
                    Allowed = t.Name is "Compilation" or "Live"
                })
                .ToList();

            _metadataProfile.ReleaseStatuses = new List<ProfileReleaseStatusItem>
            {
                new ProfileReleaseStatusItem { ReleaseStatus = ReleaseStatus.Official, Allowed = true },
                new ProfileReleaseStatusItem { ReleaseStatus = ReleaseStatus.Bootleg, Allowed = true }
            };

            var album = new AlbumResource
            {
                Type = primaryType,
                SecondaryTypes = secondaryTypes.ToList(),
                ReleaseStatuses = new List<string> { releaseStatus }
            };

            Subject.FilterAlbums(new List<AlbumResource> { album }, 1).Should().HaveCount(shouldBeIncluded ? 1 : 0);
        }

        [TestCaseSource(typeof(ReleaseStatus), "All")]
        public void should_filter_albums_by_release_status(ReleaseStatus type)
        {
            _metadataProfile.ReleaseStatuses = new List<ProfileReleaseStatusItem>
            {
                    new ProfileReleaseStatusItem
                    {
                        ReleaseStatus = type,
                        Allowed = true
                    }
            };

            var albums = GivenExampleAlbums();
            Subject.FilterAlbums(albums, 1).SelectMany(x => x.ReleaseStatuses).Distinct()
                   .Should().BeEquivalentTo(new List<string> { type.Name });
        }

        [TestCase("12fa3845-7c62-36e5-a8da-8be137155a72", "Hysteria")]
        public void should_be_able_to_get_album_detail(string mbId, string name)
        {
            var details = Subject.GetAlbumInfo(mbId);

            ValidateAlbums(new List<Album> { details.Item2 });

            details.Item2.Title.Should().Be(name);
        }

        [TestCase("12fa3845-7c62-36e5-a8da-8be137155a72", "3c186b52-ca73-46a3-a8e6-04559bfbb581", 1, 13, "Hysteria")]
        [TestCase("12fa3845-7c62-36e5-a8da-8be137155a72", "dee9ca6f-4f84-4359-82a9-b75a37ffc316", 2, 27, "Hysteria")]
        public void should_be_able_to_get_album_detail_with_release(string mbId, string release, int mediaCount, int trackCount, string name)
        {
            var details = Subject.GetAlbumInfo(mbId);

            ValidateAlbums(new List<Album> { details.Item2 });

            details.Item2.AlbumReleases.Value.Single(r => r.ForeignReleaseId == release).Media.Count.Should().Be(mediaCount);
            details.Item2.AlbumReleases.Value.Single(r => r.ForeignReleaseId == release).Tracks.Value.Count.Should().Be(trackCount);
            details.Item2.Title.Should().Be(name);
        }

        [Test]
        public void getting_details_of_invalid_artist()
        {
            Assert.Throws<ArtistNotFoundException>(() => Subject.GetArtistInfo("66c66aaa-6e2f-4930-8610-912e24c63ed1", 1));
        }

        [Test]
        public void getting_details_of_invalid_guid_for_artist()
        {
            Assert.Throws<BadRequestException>(() => Subject.GetArtistInfo("66c66aaa-6e2f-4930-aaaaaa", 1));
        }

        [Test]
        public void getting_details_of_invalid_album()
        {
            Assert.Throws<AlbumNotFoundException>(() => Subject.GetAlbumInfo("66c66aaa-6e2f-4930-8610-912e24c63ed1"));
        }

        [Test]
        public void getting_details_of_invalid_guid_for_album()
        {
            Assert.Throws<BadRequestException>(() => Subject.GetAlbumInfo("66c66aaa-6e2f-4930-aaaaaa"));
        }

        private void ValidateArtist(Artist artist)
        {
            artist.Should().NotBeNull();
            artist.Name.Should().NotBeNullOrWhiteSpace();
            artist.CleanName.Should().Be(Parser.Parser.CleanArtistName(artist.Name));
            artist.SortName.Should().Be(Parser.Parser.NormalizeTitle(artist.Name));
            artist.Metadata.Value.Overview.Should().NotBeNullOrWhiteSpace();
            artist.Metadata.Value.Images.Should().NotBeEmpty();
            artist.ForeignArtistId.Should().NotBeNullOrWhiteSpace();
        }

        private void ValidateAlbums(List<Album> albums, bool idOnly = false)
        {
            albums.Should().NotBeEmpty();

            foreach (var album in albums)
            {
                album.ForeignAlbumId.Should().NotBeNullOrWhiteSpace();
                if (!idOnly)
                {
                    ValidateAlbum(album);
                }
            }

            // if atleast one album has title it means parse it working.
            if (!idOnly)
            {
                albums.Should().Contain(c => !string.IsNullOrWhiteSpace(c.Title));
            }
        }

        private void ValidateAlbum(Album album)
        {
            album.Should().NotBeNull();

            album.Title.Should().NotBeNullOrWhiteSpace();
            album.AlbumType.Should().NotBeNullOrWhiteSpace();

            album.Should().NotBeNull();

            if (album.ReleaseDate.HasValue)
            {
                album.ReleaseDate.Value.Kind.Should().Be(DateTimeKind.Utc);
            }
        }
    }
}
