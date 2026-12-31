using System.Drawing;
using System.Text.Json.Nodes;

namespace Soulmate.Core;

/// <summary>Where a group of tabs is: in the main view, at a side of the window, or in a window of its own.</summary>
public enum DockPlace { Main, Left, Right, Top, Bottom, Window }

/// <summary>Where something is dropped on a group: as a tab, or beside the group.</summary>
public enum DockZone { Fill, Left, Right, Top, Bottom }

/// <summary>A tab, which can be a file or a panel. The layout treats both the same.</summary>
public sealed class DockItem(string name)
{
    /// <summary>What identifies the tab in the saved layout.</summary>
    public string Name { get; set; } = name;
    /// <summary>What the tab shows, or null while it is not there, such as the panel of a plugin that is turned off.</summary>
    public object? Content { get; set; }
    /// <summary>Whether the user has not closed it. A closed panel remembers its place.</summary>
    public bool IsOpen { get; internal set; } = true;
    public bool HasTab => IsOpen && Content is not null;
    /// <summary>The later the tab was used, the higher.</summary>
    public long LastUsed { get; internal set; }
    public DockGroup? Group { get; internal set; }
}

/// <summary>A group of tabs, or a split with several of them.</summary>
public abstract class DockNode
{
    public DockSplit? Parent { get; internal set; }
    /// <summary>The share of the space of the parent.</summary>
    public double Weight { get; internal set; } = 1;
    /// <summary>The width or height that the node got the last time, in the direction of the parent.</summary>
    internal int Extent { get; set; }
    public abstract bool IsShown { get; }
    public abstract IEnumerable<DockGroup> Groups { get; }
}

public sealed class DockGroup : DockNode
{
    internal List<DockItem> List { get; } = [];

    public IReadOnlyList<DockItem> Items => List;
    /// <summary>The items with a tab, in the order of their tabs.</summary>
    public IEnumerable<DockItem> Tabs => List.Where(item => item.HasTab);
    /// <summary>The tab that was chosen, also while it is not there.</summary>
    public DockItem? Chosen { get; internal set; }
    /// <summary>The tab in front.</summary>
    public DockItem? Active => Chosen is { HasTab: true } ? Chosen : Tabs.FirstOrDefault();
    public long LastUsed { get; internal set; }

    /// <summary>Puts a tab in front without using it.</summary>
    public void Choose(DockItem item) => Chosen = List.Contains(item) ? item : throw new ArgumentException("The tab is in another group.", nameof(item));

    public override bool IsShown => List.Exists(item => item.HasTab);
    public override IEnumerable<DockGroup> Groups => [this];
}

/// <summary>Several groups beside each other, or on top of each other.</summary>
public sealed class DockSplit(bool isHorizontal) : DockNode
{
    /// <summary>Whether the children are side by side.</summary>
    public bool IsHorizontal { get; } = isHorizontal;
    public List<DockNode> Children { get; } = [];
    public override bool IsShown => Children.Exists(child => child.IsShown);
    public override IEnumerable<DockGroup> Groups => Children.SelectMany(child => child.Groups);
}

/// <summary>The main view, a side, or a window. Each can be split into groups.</summary>
public sealed class DockRegion(DockPlace place)
{
    public DockPlace Place { get; } = place;
    public DockNode? Root { get; internal set; }
    /// <summary>The width or height of a side. Zero stands for the usual one.</summary>
    public int Size { get; set; }
    /// <summary>Whether the user has hidden the whole side.</summary>
    public bool IsCollapsed { get; set; }
    /// <summary>The place of a window on the screen.</summary>
    public Rectangle Bounds { get; set; }
    internal int Extent { get; set; }
    public bool IsShown => !IsCollapsed && Root?.IsShown == true;
    public IEnumerable<DockGroup> Groups => Root?.Groups ?? [];
}

/// <summary>The space between two groups, which the user can drag.</summary>
public sealed record DockDivider(Rectangle Bounds, bool IsVertical, DockRegion? Region, DockNode? Before, DockNode? After);

/// <summary>What <see cref="DockLayout.Arrange"/> found out.</summary>
public sealed record DockArrangement(IReadOnlyList<(DockGroup Group, Rectangle Bounds)> Groups, IReadOnlyList<DockDivider> Dividers);

/// <summary>
/// The arrangement of all tabs. The main view and the sides consist of the same groups, so a file or a panel can be in any of them.
/// It knows nothing about controls.
/// </summary>
public sealed class DockLayout
{
    private readonly List<DockRegion> windows = [];
    private long clock;

    public DockRegion Main { get; } = new(DockPlace.Main) { Root = new DockGroup() };
    public DockRegion Left { get; private set; } = new(DockPlace.Left);
    public DockRegion Right { get; private set; } = new(DockPlace.Right);
    public DockRegion Top { get; } = new(DockPlace.Top);
    public DockRegion Bottom { get; } = new(DockPlace.Bottom);
    public IReadOnlyList<DockRegion> Windows => windows;
    public IEnumerable<DockRegion> Regions => [Left, Top, Main, Bottom, Right, .. windows];
    public IEnumerable<DockGroup> Groups => Regions.SelectMany(region => region.Groups);
    public IEnumerable<DockItem> Items => Groups.SelectMany(group => group.Items);

    /// <summary>The group of the main view that was used last, where files open. There is always one.</summary>
    public DockGroup MainGroup => Main.Groups.Where(group => group.IsShown).MaxBy(group => group.LastUsed) ?? Main.Groups.First();

    public DockRegion this[DockPlace place] => place switch
    {
        DockPlace.Main => Main, DockPlace.Left => Left, DockPlace.Right => Right, DockPlace.Top => Top, DockPlace.Bottom => Bottom,
        _ => throw new ArgumentOutOfRangeException(nameof(place))
    };

    public DockItem? Find(string name) => Items.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    public DockItem? Find(object content) => Items.FirstOrDefault(item => item.Content == content);

    public DockRegion RegionOf(DockNode node)
    {
        while (node.Parent is { } parent)
            node = parent;
        return Regions.First(region => region.Root == node);
    }

    public DockRegion RegionOf(DockItem item) => RegionOf(item.Group ?? throw new ArgumentException("The tab is not in the layout.", nameof(item)));

    /// <summary>Whether the tab is there, although another one can be in front of it.</summary>
    public bool IsShown(DockItem item) => item is { HasTab: true, Group: not null } && !RegionOf(item).IsCollapsed;

    // --- Tabs ------------------------------------------------------------------------------------

    /// <summary>Adds a tab where the layout remembers it, or else at the end of the last used group of the place.</summary>
    public DockItem Add(string name, object content, DockPlace place)
    {
        if (Find(name) is { } known)
        {
            if (known.Content is not null)
                throw new ArgumentException($"The layout already has a tab with the name {name}.", nameof(name));
            known.Content = content;
            return known;
        }
        DockItem item = new(name) { Content = content };
        DockGroup group = place == DockPlace.Main ? MainGroup : GroupIn(this[place]);
        Insert(group, item, group.List.Count);
        return item;
    }

    private static DockGroup GroupIn(DockRegion region)
    {
        region.Root ??= new DockGroup();
        return region.Groups.Where(group => group.IsShown).MaxBy(group => group.LastUsed) ?? region.Groups.First();
    }

    private static void Insert(DockGroup group, DockItem item, int index)
    {
        group.List.Insert(Math.Clamp(index, 0, group.List.Count), item);
        item.Group = group;
        group.Chosen ??= item;
    }

    /// <summary>Brings a tab to the front, and shows its side if it was hidden.</summary>
    public void Activate(DockItem item)
    {
        item.IsOpen = true;
        RegionOf(item).IsCollapsed = false;
        item.Group!.Chosen = item;
        item.LastUsed = item.Group.LastUsed = ++clock;
    }

    /// <summary>Hides a tab. It comes back at the same place.</summary>
    public void Close(DockItem item)
    {
        ChooseNeighbor(item);
        item.IsOpen = false;
    }

    /// <summary>Removes a tab together with its place.</summary>
    public void Remove(DockItem item)
    {
        Detach(item);
        CleanUp();
    }

    /// <summary>Removes tabs of the saved layout that have not come back.</summary>
    public void Remove(Func<DockItem, bool> condition)
    {
        foreach (DockItem item in Items.Where(condition).ToArray())
            Detach(item);
        CleanUp();
    }

    private static void ChooseNeighbor(DockItem item)
    {
        if (item.Group is not { } group || group.Chosen != item)
            return;
        // The tab at the right becomes active, or the one at the left if it was the last one.
        int index = group.List.IndexOf(item);
        group.Chosen = group.List.Skip(index + 1).FirstOrDefault(other => other.HasTab) ?? group.List.Take(index).LastOrDefault(other => other.HasTab);
    }

    private static void Detach(DockItem item)
    {
        ChooseNeighbor(item);
        item.Group?.List.Remove(item);
        item.Group = null;
    }

    // --- Move ------------------------------------------------------------------------------------

    /// <summary>
    /// Drops tabs on a group, as tabs at an index of <see cref="DockGroup.Items"/> or at the end, or in a new group beside it.
    /// </summary>
    public bool Move(IReadOnlyList<DockItem> items, DockGroup target, DockZone zone, int index = -1)
    {
        if (items.Count == 0)
            return false;
        if (zone != DockZone.Fill)
        {
            // A group cannot be beside itself.
            if (target.Tabs.Any() && target.Tabs.All(items.Contains))
                return false;
            DockGroup group = new();
            Take(items, group);
            InsertBeside(target, group, zone);
        }
        else
        {
            DockItem? next = index < 0 ? null : target.List.Skip(index).FirstOrDefault(item => !items.Contains(item));
            if (items.All(target.List.Contains) && index < 0)
                return false;
            foreach (DockItem item in items)
                Detach(item);
            foreach (DockItem item in items)
                Insert(target, item, next is null ? target.List.Count : target.List.IndexOf(next));
        }
        Finish(items);
        return true;
    }

    /// <summary>Moves tabs to a side. They join its tabs, or get a group of their own at the outer edge.</summary>
    public bool Move(IReadOnlyList<DockItem> items, DockPlace place, bool atEdge = false)
    {
        if (items.Count == 0)
            return false;
        DockRegion region = this[place];
        if (!atEdge || !region.IsShown || place == DockPlace.Main)
            return Move(items, place == DockPlace.Main ? MainGroup : GroupIn(region), DockZone.Fill);
        if (region.Groups.SelectMany(group => group.Tabs).All(items.Contains))
            return false;
        DockGroup added = new();
        Take(items, added);
        bool horizontal = place is DockPlace.Left or DockPlace.Right;
        DockNode root = region.Root!;
        if (root is not DockSplit split || split.IsHorizontal != horizontal)
        {
            split = new DockSplit(horizontal);
            Append(split, root, 0);
            region.Root = split;
        }
        added.Weight = split.Children.Average(child => child.Weight);
        Append(split, added, place is DockPlace.Left or DockPlace.Top ? 0 : split.Children.Count);
        // The new group does not take its space from the others.
        region.Size += region.Size / Math.Max(1, split.Children.Count - 1);
        Finish(items);
        return true;
    }

    /// <summary>Moves tabs into a new window.</summary>
    public DockRegion MoveToWindow(IReadOnlyList<DockItem> items, Rectangle bounds)
    {
        DockGroup group = new();
        Take(items, group);
        DockRegion region = new(DockPlace.Window) { Root = group, Bounds = bounds };
        windows.Add(region);
        Finish(items);
        return region;
    }

    private static void Take(IReadOnlyList<DockItem> items, DockGroup group)
    {
        foreach (DockItem item in items)
        {
            Detach(item);
            Insert(group, item, group.List.Count);
        }
    }

    private void Finish(IReadOnlyList<DockItem> items)
    {
        CleanUp();
        Activate(items.MaxBy(item => item.LastUsed)!);
    }

    private static void Append(DockSplit split, DockNode node, int index)
    {
        split.Children.Insert(index, node);
        node.Parent = split;
    }

    private void InsertBeside(DockGroup target, DockGroup added, DockZone zone)
    {
        bool horizontal = zone is DockZone.Left or DockZone.Right;
        int after = zone is DockZone.Right or DockZone.Bottom ? 1 : 0;
        if (target.Parent is not { } parent || parent.IsHorizontal != horizontal)
        {
            DockSplit split = new(horizontal) { Weight = target.Weight };
            Replace(target, split);
            target.Weight = 1;
            Append(split, target, 0);
            parent = split;
        }
        target.Weight = added.Weight = target.Weight / 2;
        Append(parent, added, parent.Children.IndexOf(target) + after);
    }

    private void Replace(DockNode node, DockNode replacement)
    {
        if (node.Parent is { } parent)
        {
            parent.Children[parent.Children.IndexOf(node)] = replacement;
            replacement.Parent = parent;
        }
        else
        {
            RegionOf(node).Root = replacement;
            replacement.Parent = null;
        }
        node.Parent = null;
    }

    /// <summary>Removes groups without tabs, and splits with one child.</summary>
    private void CleanUp()
    {
        foreach (DockRegion region in Regions)
        {
            region.Root = region.Root is { } root ? Simplify(root) : null;
            if (region.Root is { } node)
                node.Parent = null;
        }
        Main.Root ??= new DockGroup();
        windows.RemoveAll(window => window.Root is null);

        static DockNode? Simplify(DockNode node)
        {
            if (node is DockGroup group)
                return group.List.Count > 0 ? group : null;
            DockSplit split = (DockSplit)node;
            DockNode[] children = [.. split.Children.Select(Simplify).OfType<DockNode>()];
            split.Children.Clear();
            foreach (DockNode child in children)
                Append(split, child, split.Children.Count);
            if (split.Children is not [var only])
                return split.Children.Count > 0 ? split : null;
            only.Weight = split.Weight;
            only.Parent = null;
            return only;
        }
    }

    // --- Sides -----------------------------------------------------------------------------------

    /// <summary>Hides or shows a side with all of its tabs.</summary>
    /// <returns>Whether the side has any tabs.</returns>
    public bool Toggle(DockPlace place)
    {
        DockRegion region = this[place];
        DockItem[] items = [.. region.Groups.SelectMany(group => group.Items).Where(item => item.Content is not null)];
        if (items.Length == 0)
            return false;
        if (region.IsShown)
        {
            region.IsCollapsed = true;
            return true;
        }
        region.IsCollapsed = false;
        // The user has closed them one by one.
        if (!region.IsShown)
            Array.ForEach(items, item => item.IsOpen = true);
        return true;
    }

    /// <summary>Swaps everything at the left with everything at the right.</summary>
    public void Flip()
    {
        (DockRegion left, DockRegion right) = (Left, Right);
        Left = new DockRegion(DockPlace.Left) { Root = right.Root, Size = right.Size, IsCollapsed = right.IsCollapsed };
        Right = new DockRegion(DockPlace.Right) { Root = left.Root, Size = left.Size, IsCollapsed = left.IsCollapsed };
    }

    // --- Sizes -----------------------------------------------------------------------------------

    /// <summary>
    /// Computes the places of all groups of the main window. The usual size has the width of a side and the height of the bottom
    /// until the user changes them.
    /// </summary>
    public DockArrangement Arrange(Rectangle area, int gap, int minimum, Size usual)
    {
        List<(DockGroup, Rectangle)> groups = [];
        List<DockDivider> dividers = [];
        Side(Left, true, true);
        Side(Right, true, false);
        Side(Top, false, true);
        Side(Bottom, false, false);
        if (Main.IsShown)
            Place(Main.Root!, area, gap, groups, dividers);
        else
            groups.Add((MainGroup, area));
        return new DockArrangement(groups, dividers);

        void Side(DockRegion region, bool vertical, bool first)
        {
            if (!region.IsShown)
                return;
            int length = vertical ? area.Width : area.Height;
            if (region.Size <= 0)
                region.Size = vertical ? usual.Width : usual.Height;
            // The main view, and a side that comes later, keep some space.
            int size = region.Extent = Math.Clamp(region.Size, Math.Min(minimum, length / 3), Math.Max(minimum, length - minimum * 2 - gap));
            Rectangle bounds, divider;
            if (vertical)
            {
                bounds = new Rectangle(first ? area.Left : area.Right - size, area.Y, size, area.Height);
                divider = new Rectangle(first ? bounds.Right : bounds.Left - gap, area.Y, gap, area.Height);
                area = new Rectangle(first ? divider.Right : area.X, area.Y, Math.Max(0, area.Width - size - gap), area.Height);
            }
            else
            {
                bounds = new Rectangle(area.X, first ? area.Top : area.Bottom - size, area.Width, size);
                divider = new Rectangle(area.X, first ? bounds.Bottom : bounds.Top - gap, area.Width, gap);
                area = new Rectangle(area.X, first ? divider.Bottom : area.Y, area.Width, Math.Max(0, area.Height - size - gap));
            }
            dividers.Add(new DockDivider(divider, vertical, region, null, null));
            Place(region.Root!, bounds, gap, groups, dividers);
        }
    }

    /// <summary>Computes the places of the groups of a window.</summary>
    public static DockArrangement ArrangeWindow(DockRegion window, Rectangle area, int gap)
    {
        List<(DockGroup, Rectangle)> groups = [];
        List<DockDivider> dividers = [];
        if (window.IsShown)
            Place(window.Root!, area, gap, groups, dividers);
        return new DockArrangement(groups, dividers);
    }

    private static void Place(DockNode node, Rectangle area, int gap, List<(DockGroup, Rectangle)> groups, List<DockDivider> dividers)
    {
        if (node is DockGroup group)
        {
            groups.Add((group, area));
            return;
        }
        DockSplit split = (DockSplit)node;
        DockNode[] children = [.. split.Children.Where(child => child.IsShown)];
        int position = split.IsHorizontal ? area.X : area.Y;
        int space = Math.Max(0, (split.IsHorizontal ? area.Width : area.Height) - gap * (children.Length - 1));
        double weights = children.Sum(child => child.Weight);
        for (int i = 0; i < children.Length; i++)
        {
            DockNode child = children[i];
            // The last one gets what remains, so that no pixel is lost.
            int size = child.Extent = i == children.Length - 1 ? space : (int)Math.Round(space * child.Weight / weights);
            space -= size;
            weights -= child.Weight;
            Place(child, split.IsHorizontal ? new Rectangle(position, area.Y, size, area.Height) : new Rectangle(area.X, position, area.Width, size), gap, groups, dividers);
            position += size;
            if (i == children.Length - 1)
                break;
            dividers.Add(new DockDivider(split.IsHorizontal ? new Rectangle(position, area.Y, gap, area.Height) : new Rectangle(area.X, position, area.Width, gap),
                split.IsHorizontal, null, child, children[i + 1]));
            position += gap;
        }
    }

    /// <summary>Moves a divider to the right or down. The layout has to be arranged again afterwards.</summary>
    public static void Resize(DockDivider divider, int distance, int minimum)
    {
        if (divider.Region is { } region)
        {
            region.Size = Math.Max(minimum, region.Extent + (region.Place is DockPlace.Left or DockPlace.Top ? distance : -distance));
            return;
        }
        (DockNode before, DockNode after) = (divider.Before!, divider.After!);
        int space = before.Extent + after.Extent;
        if (space <= minimum * 2)
            return;
        double weight = before.Weight + after.Weight;
        before.Weight = weight * Math.Clamp(before.Extent + distance, minimum, space - minimum) / space;
        after.Weight = weight - before.Weight;
    }

    /// <summary>What dropping at a point does: near an edge it splits, and in the middle it adds a tab.</summary>
    public static DockZone ZoneAt(Rectangle bounds, Point point)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return DockZone.Fill;
        double x = (point.X - bounds.X) / (double)bounds.Width, y = (point.Y - bounds.Y) / (double)bounds.Height;
        (double distance, DockZone zone) = new[] { (x, DockZone.Left), (1 - x, DockZone.Right), (y, DockZone.Top), (1 - y, DockZone.Bottom) }.MinBy(edge => edge.Item1);
        return distance < 0.25 ? zone : DockZone.Fill;
    }

    // --- Saved layout ----------------------------------------------------------------------------

    /// <param name="keep">Which tabs are worth remembering.</param>
    public JsonObject Save(Func<DockItem, bool> keep)
    {
        JsonObject result = new();
        foreach (DockRegion region in new[] { Main, Left, Right, Top, Bottom })
            result[region.Place.ToString().ToLowerInvariant()] = SaveRegion(region);
        result["windows"] = new JsonArray([.. windows.Select(SaveRegion).Where(window => window.ContainsKey("root"))]);
        return result;

        JsonObject SaveRegion(DockRegion region)
        {
            JsonObject json = new();
            if (region.Root is { } root && SaveNode(root) is { } node)
                json["root"] = node;
            if (region.Size > 0)
                json["size"] = region.Size;
            if (region.IsCollapsed)
                json["collapsed"] = true;
            if (region.Place == DockPlace.Window)
                json["bounds"] = new JsonArray(region.Bounds.X, region.Bounds.Y, region.Bounds.Width, region.Bounds.Height);
            return json;
        }

        JsonObject? SaveNode(DockNode node)
        {
            JsonObject json = new() { ["weight"] = Math.Round(node.Weight, 4) };
            if (node is DockSplit split)
            {
                JsonNode[] children = [.. split.Children.Select(SaveNode).OfType<JsonNode>()];
                json["split"] = split.IsHorizontal ? "horizontal" : "vertical";
                json["children"] = new JsonArray(children);
                return children.Length > 0 ? json : null;
            }
            DockGroup group = (DockGroup)node;
            DockItem[] items = [.. group.Items.Where(keep)];
            json["items"] = Names(items);
            json["closed"] = Names(items.Where(item => !item.IsOpen));
            json["active"] = group.Chosen is { } chosen && items.Contains(chosen) ? chosen.Name : null;
            return items.Length > 0 ? json : null;
        }

        static JsonArray Names(IEnumerable<DockItem> items) => new([.. items.Select(item => (JsonNode)item.Name)]);
    }

    /// <summary>Reads a layout. Its tabs appear when something with their name is added.</summary>
    public static DockLayout Load(JsonNode? json)
    {
        DockLayout layout = new();
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (DockRegion region in new[] { layout.Main, layout.Left, layout.Right, layout.Top, layout.Bottom })
            LoadRegion(region, json.Get(region.Place.ToString().ToLowerInvariant()));
        foreach (JsonNode window in json.Get("windows").Items())
        {
            if (window.Get("bounds").Items().Select(value => value.AsInt() ?? 0).ToArray() is not [int x, int y, > 0 and int width, > 0 and int height])
                continue;
            DockRegion region = new(DockPlace.Window) { Bounds = new Rectangle(x, y, width, height) };
            LoadRegion(region, window);
            layout.windows.Add(region);
        }
        layout.CleanUp();
        return layout;

        void LoadRegion(DockRegion region, JsonNode? source)
        {
            region.Root = LoadNode(source.Get("root"), 0);
            region.Size = Math.Max(0, source.Get("size").AsInt() ?? 0);
            region.IsCollapsed = region.Place != DockPlace.Main && source.Get("collapsed").AsBool() == true;
        }

        DockNode? LoadNode(JsonNode? source, int depth)
        {
            if (source is not JsonObject || depth > 20)
                return null;
            DockNode node;
            if (source.GetString("split") is { } direction)
            {
                DockSplit split = new(direction == "horizontal");
                foreach (DockNode child in source.Get("children").Items().Select(child => LoadNode(child, depth + 1)).OfType<DockNode>())
                    Append(split, child, split.Children.Count);
                node = split;
            }
            else
            {
                DockGroup group = new();
                string[] closed = [.. source.Get("closed").Strings()];
                foreach (string name in source.Get("items").Strings().Where(names.Add))
                    Insert(group, new DockItem(name) { IsOpen = !closed.Contains(name) }, group.List.Count);
                group.Chosen = group.List.Find(item => item.Name == source.GetString("active")) ?? group.Chosen;
                node = group;
            }
            node.Weight = source.Get("weight").AsNumber() is > 0 and < 1e6 and { } weight ? weight : 1;
            return node;
        }
    }
}
