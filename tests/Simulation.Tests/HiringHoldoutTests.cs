using Xunit;

namespace Simulation.Tests;

public class HiringHoldoutTests
{
    [Theory]
    [InlineData(7, 27, 15, 7, 7, 1, new int[] { 4, 5 })]
    [InlineData(7, 27, 15, 4, 7, 1, new int[] { 4 })]
    [InlineData(7, 27, 15, 7, 2, 1, new int[] { 5 })]
    [InlineData(6, 27, 15, 7, 7, 1, new int[] { 4 })]
    [InlineData(7, 27, 15, 7, 7, 2, new int[] { 5 })]
    [InlineData(7, 27, 15, 7, 7, 3, new int[] { 6 })]
    [InlineData(7, 27, 15, 2, 3, 3, new int[] { 2 })]
    public void SettledSupportAccountsForRemaindersAndCapacity(int population, int wageA, int wageB,
        int capacityA, int capacityB, int exponent, int[] expected) =>
        Assert.Equal(expected, HiringHoldout.Admissible(population, wageA, wageB, capacityA, capacityB, exponent));

    [Fact]
    public void AllAmbiguousYieldsMissingUniqueMaeButImpossibleForecastStillCounts()
    {
        var result = HiringHoldoutAssessment.From([new(290, 5, 6, 4, [4, 5])]);
        Assert.Equal(0, result.InformativeCells);
        Assert.Equal(1, result.TiedCells);
        Assert.Equal(1, result.ImpossibleBefore);
        Assert.Equal(0, result.ImpossibleAfter);
        Assert.Null(result.UniqueMaeBefore);
        Assert.Null(result.UniqueMaeAfter);
    }
}
