namespace Randnotiz.Core.Tests;

/// <summary>Umsortieren per Ziehen (ab 0.18.0): Lücke zwischen Einträgen in die neue Stelle umrechnen.</summary>
public class ReorderTests
{
    [Theory]
    [InlineData(2, 0, 0)] // ganz nach vorn
    [InlineData(2, 1, 1)]
    [InlineData(2, 4, 3)] // hinter den Eintrag 3: alles rückt auf
    [InlineData(2, 5, 4)] // ans Ende von fünf Einträgen
    [InlineData(0, 5, 4)]
    [InlineData(4, 0, 0)]
    public void Gap_becomes_new_index(int from, int gap, int expected) => Assert.Equal(expected, Reorder.IndexForGap(from, gap));

    [Fact]
    public void Gaps_next_to_the_item_change_nothing()
    {
        Assert.False(Reorder.Changes(2, 2));
        Assert.False(Reorder.Changes(2, 3));
        Assert.True(Reorder.Changes(2, 1));
        Assert.True(Reorder.Changes(2, 4));
        Assert.False(Reorder.Changes(0, 0));
        Assert.True(Reorder.Changes(0, 5));
    }

    [Fact]
    public void Move_puts_the_item_into_the_gap()
    {
        var items = new List<string> { "A", "B", "C", "D", "E" };
        Reorder.Move(items, 1, 4); // B zwischen D und E
        Assert.Equal(["A", "C", "D", "B", "E"], items);
        Reorder.Move(items, 4, 0); // E an den Anfang
        Assert.Equal(["E", "A", "C", "D", "B"], items);
        Reorder.Move(items, 0, 5); // E ans Ende
        Assert.Equal(["A", "C", "D", "B", "E"], items);
    }
}
