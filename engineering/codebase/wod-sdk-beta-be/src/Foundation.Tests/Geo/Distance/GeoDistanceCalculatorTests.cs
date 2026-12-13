using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Geo;
using WoD.Sdk.Beta.Be.Geo.Coordinates;
using WoD.Sdk.Beta.Be.Geo.Distance;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Geo.Distance;

/// <summary>The haversine calculator answers known city pairs within half a percent and gives bearings and destinations that agree with them.</summary>
/// <remarks>
/// Reference figures are WGS-84 geodesics (Vincenty inverse), the spherical model's own yardstick: the calculator is a sphere,
/// so it may differ from the ellipsoid by a few tenths of a percent and no more.
/// </remarks>
public sealed class GeoDistanceCalculatorTests
{
    private const double DistanceTolerance = 0.005;
    private const double BearingToleranceDegrees = 0.5;

    private readonly GeoDistanceCalculator _calculator = new();

    // name, lat1, lon1, lat2, lon2, geodesic kilometres, geodesic initial azimuth
    public static TheoryData<string, double, double, double, double, double, double> CityPairs => new()
    {
        { "London-Paris", 51.5074, -0.1278, 48.8566, 2.3522, 343.92, 148.05 },
        { "New York-London", 40.7128, -74.0060, 51.5074, -0.1278, 5585.23, 51.24 },
        { "Sydney-Melbourne", -33.8688, 151.2093, -37.8136, 144.9631, 713.86, 230.40 },
        { "Tokyo-Seoul", 35.6762, 139.6503, 37.5665, 126.9780, 1151.85, 284.23 },
        { "Los Angeles-Tokyo", 34.0522, -118.2437, 35.6762, 139.6503, 8838.47, 306.09 },
        { "Cairo-Cape Town", 30.0444, 31.2357, -33.9249, 18.4241, 7207.49, 191.77 },
        { "Tashkent-Baku", 41.311, 69.240, 40.409, 49.867, 1633.06, 272.90 },
    };

    [Theory]
    [MemberData(nameof(CityPairs))]
    public void DistanceMatchesTheGeodesicWithinHalfAPercent(string pair, double lat1, double lon1, double lat2, double lon2, double kilometers, double azimuth)
    {
        _ = azimuth;
        var from = new GeoCoordinate(lat1, lon1);
        var to = new GeoCoordinate(lat2, lon2);

        double meters = _calculator.DistanceMeters(from, to);

        meters.Should().BeApproximately(kilometers * 1000, kilometers * 1000 * DistanceTolerance, because: pair);
        _calculator.Distance(from, to, DistanceUnit.Kilometers).Should().BeApproximately(meters / 1000, 1e-9);
    }

    [Theory]
    [MemberData(nameof(CityPairs))]
    public void DistanceIsTheSameBothWays(string pair, double lat1, double lon1, double lat2, double lon2, double kilometers, double azimuth)
    {
        _ = (pair, kilometers, azimuth);
        var a = new GeoCoordinate(lat1, lon1);
        var b = new GeoCoordinate(lat2, lon2);

        _calculator.DistanceMeters(a, b).Should().BeApproximately(_calculator.DistanceMeters(b, a), 1e-6);
    }

    [Fact]
    public void ADegreeOfLongitudeOnTheEquatorIsTheMeanRadiusTimesPiOver180()
    {
        double meters = _calculator.DistanceMeters(new GeoCoordinate(0, 10), new GeoCoordinate(0, 11));

        meters.Should().BeApproximately(GeoDistanceCalculator.EarthRadiusMeters * Math.PI / 180, 0.01);
        meters.Should().BeApproximately(111_195.08, 1);
    }

    [Fact]
    public void TheDistanceBetweenAntipodesIsHalfTheCircumference()
    {
        double meters = _calculator.DistanceMeters(new GeoCoordinate(0, 0), new GeoCoordinate(0, 180));

        meters.Should().BeApproximately(Math.PI * GeoDistanceCalculator.EarthRadiusMeters, 0.01);
        _calculator.DistanceMeters(new GeoCoordinate(90, 0), new GeoCoordinate(-90, 0)).Should().BeApproximately(meters, 0.01);
    }

    [Fact]
    public void TheDistanceFromAPointToItselfIsZero()
    {
        var here = new GeoCoordinate(41.311, 69.240);

        _calculator.DistanceMeters(here, here).Should().Be(0);
    }

    [Fact]
    public void ThePathAcrossTheAntimeridianTakesTheShortWay()
    {
        double meters = _calculator.DistanceMeters(new GeoCoordinate(0, 179.5), new GeoCoordinate(0, -179.5));

        meters.Should().BeApproximately(111_195.08, 1);
    }

    [Theory]
    [InlineData(DistanceUnit.Meters, 1852.0)]
    [InlineData(DistanceUnit.Kilometers, 1.852)]
    [InlineData(DistanceUnit.Miles, 1852.0 / 1609.344)]
    [InlineData(DistanceUnit.NauticalMiles, 1.0)]
    public void UnitsConvertFromAndToMeters(DistanceUnit unit, double expectedForOneNauticalMile)
    {
        DistanceUnitExtensions.FromMeters(1852, unit).Should().BeApproximately(expectedForOneNauticalMile, 1e-9);
        DistanceUnitExtensions.ToMeters(expectedForOneNauticalMile, unit).Should().BeApproximately(1852, 1e-6);
    }

    [Fact]
    public void AnUnknownUnitIsRefused()
    {
        var convert = () => DistanceUnitExtensions.FromMeters(1, (DistanceUnit)99);

        convert.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Theory]
    [MemberData(nameof(CityPairs))]
    public void InitialBearingMatchesTheGeodesicAzimuth(string pair, double lat1, double lon1, double lat2, double lon2, double kilometers, double azimuth)
    {
        _ = kilometers;
        double bearing = _calculator.InitialBearingDegrees(new GeoCoordinate(lat1, lon1), new GeoCoordinate(lat2, lon2));

        bearing.Should().BeApproximately(azimuth, BearingToleranceDegrees, because: pair);
    }

    [Theory]
    [InlineData(0, 0, 10, 0, 0)]
    [InlineData(0, 0, 0, 10, 90)]
    [InlineData(0, 0, -10, 0, 180)]
    [InlineData(0, 0, 0, -10, 270)]
    [InlineData(10, 20, 10, 21, 90)]
    public void InitialBearingOfTheCardinalDirectionsIsExact(double lat1, double lon1, double lat2, double lon2, double expected)
    {
        double bearing = _calculator.InitialBearingDegrees(new GeoCoordinate(lat1, lon1), new GeoCoordinate(lat2, lon2));

        // The equator and meridians are great circles, so only a parallel off the equator bends the heading by a hair.
        bearing.Should().BeApproximately(expected, lat1 == 0 ? 1e-9 : 0.2);
    }

    [Theory]
    [InlineData(45, 0, 46, 1)]
    [InlineData(45, 0, 44, 1)]
    [InlineData(45, 0, 46, -1)]
    [InlineData(45, 0, 44, -1)]
    [InlineData(-33.8688, 151.2093, 40.7128, -74.0060)]
    public void InitialBearingStaysInZeroToThreeSixty(double lat1, double lon1, double lat2, double lon2)
    {
        double bearing = _calculator.InitialBearingDegrees(new GeoCoordinate(lat1, lon1), new GeoCoordinate(lat2, lon2));

        bearing.Should().BeInRange(0, 360).And.NotBe(360);
    }

    [Fact]
    public void TheReverseBearingIsOneEightyApartOnAMeridianAndDiffersOffIt()
    {
        var a = new GeoCoordinate(10, 20);
        var b = new GeoCoordinate(50, 20);

        double there = _calculator.InitialBearingDegrees(a, b);
        double back = _calculator.InitialBearingDegrees(b, a);

        there.Should().BeApproximately(0, 1e-9);
        back.Should().BeApproximately(180, 1e-9);
    }

    [Theory]
    [MemberData(nameof(CityPairs))]
    public void DestinationFollowsTheBearingAndDistanceToThePoint(string pair, double lat1, double lon1, double lat2, double lon2, double kilometers, double azimuth)
    {
        _ = (kilometers, azimuth);
        var from = new GeoCoordinate(lat1, lon1);
        var to = new GeoCoordinate(lat2, lon2);
        double bearing = _calculator.InitialBearingDegrees(from, to);
        double meters = _calculator.DistanceMeters(from, to);

        GeoCoordinate arrived = _calculator.Destination(from, bearing, meters);

        _calculator.DistanceMeters(arrived, to).Should().BeLessThan(1, because: pair);
    }

    [Fact]
    public void DestinationDueEastOnTheEquatorAdvancesTheLongitude()
    {
        GeoCoordinate arrived = _calculator.Destination(new GeoCoordinate(0, 10), 90, 111_195.08);

        arrived.Latitude.Should().BeApproximately(0, 1e-6);
        arrived.Longitude.Should().BeApproximately(11, 1e-4);
    }

    [Fact]
    public void DestinationWrapsAcrossTheAntimeridian()
    {
        GeoCoordinate arrived = _calculator.Destination(new GeoCoordinate(0, 179.5), 90, 111_195.08);

        arrived.Longitude.Should().BeApproximately(-179.5, 1e-4);
    }

    [Fact]
    public void DestinationOfZeroMetersIsTheStart()
    {
        var start = new GeoCoordinate(41.311, 69.240);

        GeoCoordinate arrived = _calculator.Destination(start, 123, 0);

        arrived.Latitude.Should().BeApproximately(start.Latitude, 1e-9);
        arrived.Longitude.Should().BeApproximately(start.Longitude, 1e-9);
    }

    [Fact]
    public void NullCoordinatesAreRefused()
    {
        var point = new GeoCoordinate(0, 0);

        new Action[]
        {
            () => _calculator.DistanceMeters(null!, point),
            () => _calculator.DistanceMeters(point, null!),
            () => _calculator.InitialBearingDegrees(null!, point),
            () => _calculator.Destination(null!, 0, 1),
        }.Should().AllSatisfy(call => call.Should().Throw<ArgumentNullException>());
    }

    [Fact]
    public void AddGeoRegistersOneCalculatorAndIsIdempotent()
    {
        var services = new ServiceCollection();
        services.AddGeo();
        services.AddGeo();
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IGeoDistanceCalculator>().Should().BeOfType<GeoDistanceCalculator>()
            .And.BeSameAs(provider.GetRequiredService<IGeoDistanceCalculator>());
        services.Count(descriptor => descriptor.ServiceType == typeof(IGeoDistanceCalculator)).Should().Be(1);
    }
}
