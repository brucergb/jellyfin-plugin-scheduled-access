using Jellyfin.Plugin.ScheduledAccess.Configuration;
using Jellyfin.Plugin.ScheduledAccess.Scheduling;

namespace Jellyfin.Plugin.ScheduledAccess.Tests;

/// <summary>
/// Tests for what gets written to a user policy, and for keeping the edits an
/// administrator makes while a restriction is in place.
/// </summary>
/// <remarks>
/// A mistake in <c>Absorb</c> corrupts the record of the original access, and
/// that is not reversible: the restriction would become permanent.
/// </remarks>
public class PolicyCalculatorTests
{
    private static readonly Guid Movies = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid Shows = Guid.Parse("22222222-0000-0000-0000-000000000002");
    private static readonly Guid Christmas = Guid.Parse("33333333-0000-0000-0000-000000000003");
    private static readonly Guid[] All = [Movies, Shows, Christmas];

    private static readonly PolicyState Everything = new([], [], true, []);

    private static PolicyState Only(params Guid[] folders) => new([], [], false, folders);

    private static void Same(PolicyState expected, PolicyState actual)
        => Assert.True(expected.Matches(actual), $"expected {Describe(expected)}, got {Describe(actual)}");

    private static string Describe(PolicyState s)
        => $"allowed=[{string.Join(',', s.AllowedTags)}] blocked=[{string.Join(',', s.BlockedTags)}] all={s.EnableAllFolders} folders=[{string.Join(',', s.EnabledFolders)}]";

    [Fact]
    public void HidingOneLibraryKeepsTheRest()
        => Same(Only(Movies, Shows), PolicyCalculator.Desired(Everything, null, [Christmas], All));

    [Fact]
    public void ALibraryAddedLaterIsPickedUp()
    {
        var added = Guid.NewGuid();
        Same(Only(Movies, Shows, added), PolicyCalculator.Desired(Everything, null, [Christmas], [.. All, added]));
    }

    [Fact]
    public void ASeasonNeverGrantsAccess()
        => Same(Only(Movies), PolicyCalculator.Desired(Only(Movies), null, [Christmas], All));

    [Fact]
    public void ADeletedLibraryChangesNothing()
        => Same(Everything, PolicyCalculator.Desired(Everything, null, [Guid.NewGuid()], All));

    [Fact]
    public void ARuleCannotRevealAnOutOfSeasonLibrary()
    {
        var listed = new ScheduleRule { LibraryIds = [Movies, Christmas] };
        var tagsOnly = new ScheduleRule { Tags = ["scary"] };

        Same(Only(Movies), PolicyCalculator.Desired(Everything, listed, [Christmas], All));
        Same(Only(Movies, Shows) with { BlockedTags = ["scary"] }, PolicyCalculator.Desired(Everything, tagsOnly, [Christmas], All));
    }

    [Fact]
    public void RuleTagsFollowTheirMode()
    {
        var original = new PolicyState(["a"], ["b"], true, []);

        Same(new(["x"], ["b"], true, []), PolicyCalculator.Desired(original, new() { Mode = TagFilterMode.AllowOnly, Tags = ["x"] }, [], All));
        Same(new(["a"], ["b", "x"], true, []), PolicyCalculator.Desired(original, new() { Mode = TagFilterMode.Block, Tags = ["x"] }, [], All));
    }

    [Fact]
    public void WithoutManualChangesTheOriginalIsUntouched()
    {
        var applied = new PolicyState(["x"], ["y"], false, [Movies]);
        Same(Everything, PolicyCalculator.Absorb(Everything, applied, applied, All));
    }

    [Fact]
    public void TagEditsAreKeptWithoutTheRuleTags()
    {
        var original = new PolicyState([], ["mine", "old"], true, []);
        var applied = original with { BlockedTags = ["mine", "old", "rule"] };
        var current = original with { BlockedTags = ["mine", "rule", "new"] };

        Same(original with { BlockedTags = ["mine", "new"] }, PolicyCalculator.Absorb(original, applied, current, All));
    }

    [Fact]
    public void UncheckingALibraryIsKeptAndTheHiddenOneComesBack()
        => Same(Only(Movies, Christmas), PolicyCalculator.Absorb(Everything, Only(Movies, Shows), Only(Movies), All));

    [Fact]
    public void CheckingALibraryIsKept()
        => Same(Only(Movies, Christmas, Shows), PolicyCalculator.Absorb(Only(Movies, Christmas), Only(Movies), Only(Movies, Shows), All));

    [Fact]
    public void GrantingAllLibrariesIsKept()
        => Same(Everything with { EnabledFolders = [Movies] }, PolicyCalculator.Absorb(Only(Movies), Only(Movies), Everything, All));

    [Fact]
    public void RevokingAllLibrariesIsKept()
        => Same(Only(Movies), PolicyCalculator.Absorb(Everything, Everything, Only(Movies), All));

    [Fact]
    public void DeletingALibraryFromTheServerIsNotAManualChange()
        => Same(Everything, PolicyCalculator.Absorb(Everything, Only(Movies, Shows), Only(Movies), [Movies, Christmas]));

    [Fact]
    public void AbsorbingTwiceIsTheSameAsOnce()
    {
        var applied = Only(Movies, Shows) with { BlockedTags = ["rule"] };
        var current = Only(Movies) with { BlockedTags = ["rule", "new"] };
        var once = PolicyCalculator.Absorb(Everything, applied, current, All);

        Same(once, PolicyCalculator.Absorb(once, applied, current, All));
    }
}
