using Jellyfin.Plugin.ScheduledAccess.Configuration;
using Jellyfin.Plugin.ScheduledAccess.Scheduling;

namespace Jellyfin.Plugin.ScheduledAccess.Tests;

/// <summary>
/// Tests for which libraries are out of season on a given date.
/// </summary>
public class SeasonResolverTests
{
    private static readonly Guid Christmas = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid Halloween = Guid.Parse("22222222-0000-0000-0000-000000000002");
    private static readonly Guid UserA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid UserB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    private static SeasonalLibrary Season(int startMonth, int startDay, int endMonth, int endDay, params Guid[] users)
        => new()
        {
            LibraryId = Christmas,
            StartMonth = startMonth,
            StartDay = startDay,
            EndMonth = endMonth,
            EndDay = endDay,
            UserIds = users
        };

    [Theory]
    [InlineData("2026-11-30T23:59:59", false)]
    [InlineData("2026-12-01T00:00:00", true)]
    [InlineData("2026-12-31T23:59:59", true)]
    [InlineData("2027-01-01T00:00:00", false)]
    [InlineData("2031-12-15T12:00:00", true)]
    public void BothEndsAreIncludedEveryYear(string moment, bool expected)
        => Assert.Equal(expected, SeasonResolver.IsInSeason(Season(12, 1, 12, 31), DateTime.Parse(moment)));

    [Theory]
    [InlineData("2026-11-30", false)]
    [InlineData("2026-12-31", true)]
    [InlineData("2027-01-01", true)]
    [InlineData("2027-01-06", true)]
    [InlineData("2027-01-07", false)]
    public void ASeasonCanRunIntoTheNextYear(string moment, bool expected)
        => Assert.Equal(expected, SeasonResolver.IsInSeason(Season(12, 1, 1, 6), DateTime.Parse(moment)));

    [Fact]
    public void ALeapDayEndWorksInACommonYear()
    {
        var season = Season(2, 1, 2, 29);

        Assert.True(SeasonResolver.IsInSeason(season, new DateTime(2027, 2, 28)));
        Assert.False(SeasonResolver.IsInSeason(season, new DateTime(2027, 3, 1)));
        Assert.True(SeasonResolver.IsInSeason(season, new DateTime(2028, 2, 29)));
    }

    [Fact]
    public void AnIncompleteEntryHidesNothing()
        => Assert.Empty(SeasonResolver.HiddenLibraries([new SeasonalLibrary { LibraryId = Christmas }], UserA, new DateTime(2026, 7, 1)));

    [Fact]
    public void NoUsersMeansEveryone()
        => Assert.Equal([Christmas], SeasonResolver.HiddenLibraries([Season(12, 1, 12, 31)], UserB, new DateTime(2026, 7, 1)));

    [Fact]
    public void ListedUsersAreTheOnlyOnesAffected()
    {
        var seasons = new[] { Season(12, 1, 12, 31, UserA) };
        var july = new DateTime(2026, 7, 1);

        Assert.Equal([Christmas], SeasonResolver.HiddenLibraries(seasons, UserA, july));
        Assert.Empty(SeasonResolver.HiddenLibraries(seasons, UserB, july));
    }

    [Fact]
    public void OneOpenSeasonIsEnoughToShowTheLibrary()
    {
        var seasons = new[] { Season(12, 1, 12, 31), Season(7, 1, 7, 31) };

        Assert.Empty(SeasonResolver.HiddenLibraries(seasons, UserA, new DateTime(2026, 7, 15)));
        Assert.Equal([Christmas], SeasonResolver.HiddenLibraries(seasons, UserA, new DateTime(2026, 8, 1)));
    }

    [Fact]
    public void LibrariesAreIndependent()
    {
        var halloween = Season(10, 1, 10, 31);
        halloween.LibraryId = Halloween;

        Assert.Equal(
            [Halloween],
            SeasonResolver.HiddenLibraries([Season(12, 1, 12, 31), halloween], UserA, new DateTime(2026, 12, 24)));
    }
}
