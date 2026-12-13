using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Geo.Coordinates;
using WoD.Sdk.Beta.Be.Geo.Geohash;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Geo.Geohash;

/// <summary>Geohash encoding matches published hashes, decoding round-trips, and neighbours are the cells one step away in each direction.</summary>
public sealed class GeohashMapperTests
{
    private const string Alphabet = "0123456789bcdefghjkmnpqrstuvwxyz";

    [Theory]
    [InlineData(57.64911, 10.40744, 11, "u4pruydqqvj")]
    [InlineData(42.6, -5.6, 5, "ezs42")]
    [InlineData(37.8324, 112.5584, 9, "ww8p1r4t8")]
    [InlineData(0, 0, 5, "s0000")]
    [InlineData(-90, -180, 4, "0000")]
    [InlineData(90, 180, 4, "zzzz")]
    public void EncodeMatchesPublishedGeohashes(double latitude, double longitude, int precision, string expected)
    {
        GeohashMapper.Encode(new GeoCoordinate(latitude, longitude), precision).Should().Be(expected);
    }

    [Fact]
    public void EncodeDefaultsToNineCharacters()
    {
        GeohashMapper.Encode(new GeoCoordinate(37.8324, 112.5584)).Should().Be("ww8p1r4t8");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    [InlineData(-1)]
    public void EncodeRefusesAPrecisionOutsideOneToTwelve(int precision)
    {
        var encode = () => GeohashMapper.Encode(new GeoCoordinate(1, 1), precision);

        encode.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void DecodeOfAKnownHashGivesItsPublishedCentre()
    {
        GeoCoordinate centre = GeohashMapper.DecodeCenter("ezs42");

        centre.Latitude.Should().BeApproximately(42.605, 0.001);
        centre.Longitude.Should().BeApproximately(-5.603, 0.001);
    }

    [Fact]
    public void DecodeIsCaseInsensitive()
    {
        GeohashMapper.Decode("EZS42").Should().Be(GeohashMapper.Decode("ezs42"));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("ezs4i")]
    [InlineData("ezs 2")]
    public void DecodeRefusesCharactersOutsideTheAlphabet(string geohash)
    {
        var decode = () => GeohashMapper.Decode(geohash);

        decode.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void DecodeAndAdjacentRefuseAnEmptyHash(string geohash)
    {
        var decode = () => GeohashMapper.Decode(geohash);
        var adjacent = () => GeohashMapper.Adjacent(geohash, GeohashDirection.North);

        decode.Should().Throw<ArgumentException>();
        adjacent.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ACellAtFiveCharactersIsTwelveBitsOfLatitudeByThirteenOfLongitude()
    {
        GeoBoundingBox cell = GeohashMapper.Decode("ezs42");

        (cell.East - cell.West).Should().BeApproximately(360.0 / 8192, 1e-12);
        (cell.North - cell.South).Should().BeApproximately(180.0 / 4096, 1e-12);
    }

    [Fact]
    public void EachExtraCharacterShrinksTheCellWithinTheLast()
    {
        var point = new GeoCoordinate(41.311, 69.240);
        GeoBoundingBox previous = GeohashMapper.Decode(GeohashMapper.Encode(point, 1));

        for (int precision = 2; precision <= 12; precision++)
        {
            GeoBoundingBox cell = GeohashMapper.Decode(GeohashMapper.Encode(point, precision));

            cell.South.Should().BeGreaterThanOrEqualTo(previous.South);
            cell.North.Should().BeLessThanOrEqualTo(previous.North);
            cell.West.Should().BeGreaterThanOrEqualTo(previous.West);
            cell.East.Should().BeLessThanOrEqualTo(previous.East);
            (cell.North - cell.South).Should().BeLessThan(previous.North - previous.South);
            previous = cell;
        }
    }

    [Theory]
    [InlineData(51.5074, -0.1278)]
    [InlineData(-33.8688, 151.2093)]
    [InlineData(40.7128, -74.0060)]
    [InlineData(41.311, 69.240)]
    [InlineData(0, 0)]
    [InlineData(89.9999, 179.9999)]
    [InlineData(-89.9999, -179.9999)]
    public void EncodeThenDecodeRoundTripsAtEveryPrecision(double latitude, double longitude)
    {
        var point = new GeoCoordinate(latitude, longitude);

        for (int precision = 1; precision <= 12; precision++)
        {
            string hash = GeohashMapper.Encode(point, precision);
            GeoBoundingBox cell = GeohashMapper.Decode(hash);

            hash.Should().HaveLength(precision);
            cell.Contains(point).Should().BeTrue($"the cell of '{hash}' holds its own point");
            GeohashMapper.Encode(cell.Center, precision).Should().Be(hash, "the centre of a cell encodes back to the cell");
            Math.Abs(cell.Center.Latitude - latitude).Should().BeLessThanOrEqualTo((cell.North - cell.South) / 2 + 1e-12);
            Math.Abs(cell.Center.Longitude - longitude).Should().BeLessThanOrEqualTo((cell.East - cell.West) / 2 + 1e-12);
        }
    }

    [Fact]
    public void EncodeThenDecodeRoundTripsForManyRandomPoints()
    {
        var random = new Random(20260927);

        for (int i = 0; i < 500; i++)
        {
            var point = new GeoCoordinate((random.NextDouble() * 180) - 90, (random.NextDouble() * 360) - 180);
            int precision = random.Next(1, 13);

            string hash = GeohashMapper.Encode(point, precision);

            GeohashMapper.Decode(hash).Contains(point).Should().BeTrue($"'{hash}' must hold {point}");
            GeohashMapper.Encode(GeohashMapper.DecodeCenter(hash), precision).Should().Be(hash);
        }
    }

    [Theory]
    [InlineData("ezs42")]
    [InlineData("u4pruydqqvj")]
    [InlineData("ww8p1r4t8")]
    [InlineData("gcpvj0")]
    [InlineData("s00000")]
    public void NeighboursAreTheCellsOneStepAwayInEachDirection(string hash)
    {
        GeoBoundingBox cell = GeohashMapper.Decode(hash);
        double width = cell.East - cell.West;
        double height = cell.North - cell.South;
        GeoCoordinate centre = cell.Center;
        (GeohashDirection Direction, double Latitude, double Longitude)[] steps =
        [
            (GeohashDirection.North, centre.Latitude + height, centre.Longitude),
            (GeohashDirection.South, centre.Latitude - height, centre.Longitude),
            (GeohashDirection.East, centre.Latitude, centre.Longitude + width),
            (GeohashDirection.West, centre.Latitude, centre.Longitude - width),
        ];

        foreach ((GeohashDirection direction, double latitude, double longitude) in steps)
        {
            GeohashMapper.Adjacent(hash, direction).Should().Be(
                GeohashMapper.Encode(new GeoCoordinate(latitude, longitude), hash.Length),
                $"{direction} of '{hash}'");
        }
    }

    [Fact]
    public void NeighboursAgreeWithEncodingOneCellAwayForManyRandomCells()
    {
        var random = new Random(7);

        for (int i = 0; i < 400; i++)
        {
            // A coarse cell at the top or bottom row has no northern or southern neighbour; the loop skips those.
            var point = new GeoCoordinate((random.NextDouble() * 120) - 60, (random.NextDouble() * 358) - 179);
            int precision = random.Next(1, 10);
            string hash = GeohashMapper.Encode(point, precision);
            GeoBoundingBox cell = GeohashMapper.Decode(hash);
            double width = cell.East - cell.West;
            double height = cell.North - cell.South;
            GeoCoordinate centre = cell.Center;
            if (centre.Latitude + height > 90 || centre.Latitude - height < -90)
            {
                continue;
            }

            GeohashMapper.Adjacent(hash, GeohashDirection.North).Should().Be(Encode(centre.Latitude + height, centre.Longitude), $"north of '{hash}'");
            GeohashMapper.Adjacent(hash, GeohashDirection.South).Should().Be(Encode(centre.Latitude - height, centre.Longitude), $"south of '{hash}'");
            GeohashMapper.Adjacent(hash, GeohashDirection.East).Should().Be(Encode(centre.Latitude, WrapLongitude(centre.Longitude + width)), $"east of '{hash}'");
            GeohashMapper.Adjacent(hash, GeohashDirection.West).Should().Be(Encode(centre.Latitude, WrapLongitude(centre.Longitude - width)), $"west of '{hash}'");

            string Encode(double latitude, double longitude) => GeohashMapper.Encode(new GeoCoordinate(latitude, longitude), precision);
        }
    }

    [Fact]
    public void NeighboursListsTheEightSurroundingCellsClockwiseFromNorth()
    {
        const string hash = "ezs42";

        IReadOnlyList<string> ring = GeohashMapper.Neighbors(hash);

        ring.Should().HaveCount(8).And.OnlyHaveUniqueItems().And.NotContain(hash);
        ring.Should().AllSatisfy(neighbour => neighbour.Should().HaveLength(hash.Length));
        ring[0].Should().Be(GeohashMapper.Adjacent(hash, GeohashDirection.North));
        ring[2].Should().Be(GeohashMapper.Adjacent(hash, GeohashDirection.East));
        ring[4].Should().Be(GeohashMapper.Adjacent(hash, GeohashDirection.South));
        ring[6].Should().Be(GeohashMapper.Adjacent(hash, GeohashDirection.West));

        GeoBoundingBox cell = GeohashMapper.Decode(hash);
        double width = cell.East - cell.West;
        double height = cell.North - cell.South;
        (double Latitude, double Longitude)[] offsets =
        [
            (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1),
        ];
        for (int i = 0; i < 8; i++)
        {
            GeoCoordinate expected = new(cell.Center.Latitude + (offsets[i].Latitude * height), cell.Center.Longitude + (offsets[i].Longitude * width));
            ring[i].Should().Be(GeohashMapper.Encode(expected, hash.Length), $"ring position {i}");
        }
    }

    [Fact]
    public void ANeighbourAcrossThePrimeMeridianLandsOnTheOtherSide()
    {
        string west = GeohashMapper.Encode(new GeoCoordinate(51.5, -0.0001), 6);

        GeohashMapper.DecodeCenter(GeohashMapper.Adjacent(west, GeohashDirection.East)).Longitude.Should().BeGreaterThan(0);
        GeohashMapper.DecodeCenter(west).Longitude.Should().BeLessThan(0);
    }

    [Fact]
    public void ANeighbourAcrossTheAntimeridianWrapsToTheOppositeEdge()
    {
        string east = GeohashMapper.Encode(new GeoCoordinate(10, 179.9999), 6);
        string west = GeohashMapper.Encode(new GeoCoordinate(10, -179.9999), 6);

        GeohashMapper.Adjacent(east, GeohashDirection.East).Should().Be(west);
        GeohashMapper.Adjacent(west, GeohashDirection.West).Should().Be(east);
    }

    [Fact]
    public void ANeighbourAcrossAParentCellBoundaryChangesThePrefix()
    {
        string hash = GeohashMapper.Encode(new GeoCoordinate(0.0001, 0.0001), 8);
        string south = GeohashMapper.Adjacent(hash, GeohashDirection.South);

        south[..1].Should().NotBe(hash[..1], "latitude 0 splits the first-level cells");
        GeohashMapper.DecodeCenter(south).Latitude.Should().BeLessThan(0);
    }

    [Fact]
    public void AdjacentThenTheOppositeReturnsTheStart()
    {
        var random = new Random(11);
        (GeohashDirection Direction, GeohashDirection Opposite)[] pairs =
        [
            (GeohashDirection.North, GeohashDirection.South),
            (GeohashDirection.East, GeohashDirection.West),
        ];

        for (int i = 0; i < 200; i++)
        {
            string hash = GeohashMapper.Encode(new GeoCoordinate((random.NextDouble() * 120) - 60, (random.NextDouble() * 358) - 179), random.Next(2, 10));
            foreach ((GeohashDirection direction, GeohashDirection opposite) in pairs)
            {
                GeohashMapper.Adjacent(GeohashMapper.Adjacent(hash, direction), opposite).Should().Be(hash);
            }
        }
    }

    [Fact]
    public void EveryCharacterOfTheAlphabetIsAValidSingleCharacterCell()
    {
        foreach (char c in Alphabet)
        {
            GeoBoundingBox cell = GeohashMapper.Decode(c.ToString());

            (cell.East - cell.West).Should().BeApproximately(45, 1e-9);
            (cell.North - cell.South).Should().BeApproximately(45, 1e-9);
        }
    }

    private static double WrapLongitude(double longitude) => longitude switch
    {
        > 180 => longitude - 360,
        < -180 => longitude + 360,
        _ => longitude,
    };
}
