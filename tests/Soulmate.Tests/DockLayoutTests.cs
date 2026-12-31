using System.Drawing;
using System.Text.Json.Nodes;
using Soulmate.Core;

namespace Soulmate.Tests;

public class DockLayoutTests
{
    private static readonly Rectangle Area = new(0, 0, 1000, 600);

    /// <summary>Panels at three sides, and two files.</summary>
    private static DockLayout Create()
    {
        DockLayout layout = new();
        foreach (string name in new[] { "Explorer", "Search" })
            layout.Add(name, name, DockPlace.Left);
        layout.Add("Outline", "Outline", DockPlace.Right);
        layout.Add("Problems", "Problems", DockPlace.Bottom);
        layout.Add("a.cs", "a.cs", DockPlace.Main);
        layout.Add("b.cs", "b.cs", DockPlace.Main);
        return layout;
    }

    private static DockArrangement Arrange(DockLayout layout) => layout.Arrange(Area, 4, 50, new Size(200, 150));
    private static string Show(DockLayout layout) =>
        string.Join(" | ", Arrange(layout).Groups.Select(entry => $"{string.Join(",", entry.Group.Tabs.Select(item => item.Name))}@{entry.Bounds.X},{entry.Bounds.Y},{entry.Bounds.Width},{entry.Bounds.Height}"));
    private static bool Move(DockLayout layout, string item, string target, DockZone zone, int index = -1) =>
        layout.Move([layout.Find(item)!], layout.Find(target)!.Group!, zone, index);

    [Fact]
    public void ArrangesTheSidesAroundTheMainView()
    {
        DockLayout layout = Create();
        Assert.Equal("Explorer,Search@0,0,200,600 | Outline@800,0,200,600 | Problems@204,450,592,150 | a.cs,b.cs@204,0,592,446", Show(layout));
        layout.Toggle(DockPlace.Left);
        layout.Close(layout.Find("Problems")!);
        Assert.Equal("Outline@800,0,200,600 | a.cs,b.cs@0,0,796,600", Show(layout));
        layout.Toggle(DockPlace.Bottom);
        layout.Activate(layout.Find("Search")!);
        Assert.Equal("Explorer,Search@0,0,200,600 | Outline@800,0,200,600 | Problems@204,450,592,150 | a.cs,b.cs@204,0,592,446", Show(layout));
        Assert.Equal("Search", layout.Left.Groups.Single().Active!.Name);
    }

    [Fact]
    public void MixesFilesAndPanelsInAnyGroup()
    {
        DockLayout layout = Create();
        // A panel as a tab between two files, and a file in a side bar.
        Assert.True(Move(layout, "Outline", "a.cs", DockZone.Fill, 1));
        Assert.True(Move(layout, "a.cs", "Explorer", DockZone.Fill));
        Assert.Equal("Explorer,Search,a.cs@0,0,200,600 | Problems@204,450,796,150 | Outline,b.cs@204,0,796,446", Show(layout));
        Assert.Equal(DockPlace.Main, layout.RegionOf(layout.Find("Outline")!).Place);
        // Within a group, the order changes.
        Assert.True(Move(layout, "a.cs", "Explorer", DockZone.Fill, 0));
        Assert.Equal(["a.cs", "Explorer", "Search"], layout.Left.Groups.Single().Items.Select(item => item.Name));
        Assert.False(Move(layout, "a.cs", "Explorer", DockZone.Fill));
        // Without any tab, the main view is still there.
        layout.Remove(layout.Find("b.cs")!);
        layout.Move([layout.Find("Outline")!], DockPlace.Bottom);
        Assert.Equal("a.cs,Explorer,Search@0,0,200,600 | Problems,Outline@204,450,796,150 | @204,0,796,446", Show(layout));
    }

    [Fact]
    public void SplitsGroupsAnywhere()
    {
        DockLayout layout = Create();
        Assert.True(Move(layout, "b.cs", "a.cs", DockZone.Right));
        Assert.True(Move(layout, "Problems", "b.cs", DockZone.Bottom));
        Assert.True(Move(layout, "Search", "Explorer", DockZone.Top));
        Assert.Equal("Search@0,0,200,298 | Explorer@0,302,200,298 | Outline@800,0,200,600 | a.cs@204,0,294,600 | b.cs@502,0,294,298 | Problems@502,302,294,298", Show(layout));
        Assert.False(Move(layout, "a.cs", "a.cs", DockZone.Left));
        // The files stay in the main view, so hiding a side does not hide them.
        layout.Toggle(DockPlace.Right);
        Assert.True(layout.IsShown(layout.Find("b.cs")!));
        Assert.False(layout.IsShown(layout.Find("Outline")!));
        // A split with one group left is gone.
        layout.Remove(layout.Find("b.cs")!);
        layout.Remove(layout.Find("a.cs")!);
        Assert.IsType<DockGroup>(layout.Main.Root);
        // The outer edge of a side makes a new column.
        Assert.True(layout.Move([layout.Find("Problems")!], DockPlace.Left, true));
        Assert.Equal(3, layout.Left.Groups.Count());
        Assert.Equal("Problems", Assert.IsType<DockSplit>(layout.Left.Root).Children[0].Groups.Single().Active!.Name);
    }

    [Fact]
    public void DividersChangeOnlyTheirNeighbors()
    {
        DockLayout layout = Create();
        Move(layout, "b.cs", "a.cs", DockZone.Right);
        DockArrangement arrangement = Arrange(layout);
        Assert.Equal(4, arrangement.Dividers.Count);
        DockLayout.Resize(arrangement.Dividers.Single(divider => divider.Region == layout.Right), 40, 50);
        DockLayout.Resize(arrangement.Dividers.Single(divider => divider.Region is null), -94, 50);
        Assert.Equal("Explorer,Search@0,0,200,600 | Outline@840,0,160,600 | Problems@204,450,632,150 | a.cs@204,0,214,446 | b.cs@422,0,414,446", Show(layout));
        // In a tiny window, nothing is negative.
        Assert.All(layout.Arrange(new Rectangle(0, 0, 60, 30), 4, 50, new Size(200, 150)).Groups, entry => Assert.True(entry.Bounds is { Width: >= 0, Height: >= 0 }));
    }

    [Fact]
    public void FlipsAndRemembers()
    {
        DockLayout layout = Create();
        layout.Find("Outline")!.Content = null;
        layout.MoveToWindow([layout.Find("b.cs")!], new Rectangle(10, 20, 300, 400));
        Move(layout, "Search", "a.cs", DockZone.Left);
        layout.Flip();
        layout.Close(layout.Find("Problems")!);
        JsonObject saved = JsonNode.Parse(layout.Save(item => item.Name != "a.cs").ToJsonString())!.AsObject();

        DockLayout loaded = DockLayout.Load(saved);
        foreach (string name in new[] { "Explorer", "Search", "Outline", "Problems", "b.cs", "new" })
            loaded.Add(name, name, name == "new" ? DockPlace.Right : DockPlace.Main);
        Assert.Equal((DockPlace.Right, DockPlace.Main, DockPlace.Left, DockPlace.Bottom, DockPlace.Window),
            (Place("Explorer"), Place("Search"), Place("Outline"), Place("Problems"), Place("b.cs")));
        Assert.Equal(["Explorer", "new"], loaded.Right.Groups.Single().Items.Select(item => item.Name));
        Assert.False(loaded.IsShown(loaded.Find("Problems")!));
        Assert.Equal(new Rectangle(10, 20, 300, 400), Assert.Single(loaded.Windows).Bounds);
        // A window without tabs is gone.
        loaded.Move([loaded.Find("b.cs")!], DockPlace.Main);
        Assert.Empty(loaded.Windows);

        DockPlace Place(string name) => loaded.RegionOf(loaded.Find(name)!).Place;
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{ \"main\": 5, \"left\": { \"root\": { \"split\": \"horizontal\", \"children\": [{}, 3] }, \"size\": -4 }, \"windows\": [{ \"bounds\": [1] }] }")]
    [InlineData("{ \"main\": { \"root\": { \"items\": [\"x\", \"x\"], \"weight\": 0 } }, \"left\": { \"root\": { \"items\": [\"X\"] } } }")]
    public void SurvivesABrokenFile(string json)
    {
        DockLayout layout = DockLayout.Load(JsonNode.Parse(json));
        layout.Add("x", "x", DockPlace.Left);
        Assert.Single(layout.Items);
        Arrange(layout);
    }

    [Theory]
    [InlineData(5, 50, DockZone.Left)]
    [InlineData(95, 50, DockZone.Right)]
    [InlineData(50, 5, DockZone.Top)]
    [InlineData(40, 90, DockZone.Bottom)]
    [InlineData(50, 50, DockZone.Fill)]
    public void FindsTheZone(int x, int y, DockZone zone) => Assert.Equal(zone, DockLayout.ZoneAt(new Rectangle(100, 100, 100, 100), new Point(100 + x, 100 + y)));
}
