using System.Text.RegularExpressions;

namespace DrSounds.Soulmate.Internal.Packages;

/// <summary>
/// The identifier of a plugin on NuGet: DrSounds.Soulmate.App.&lt;VendorId&gt;.&lt;AppId&gt;. It is also the name of the main assembly and
/// of its root namespace, so both parts have to be valid there.
/// </summary>
public sealed partial record PluginPackageId(string Vendor, string App)
{
    public const string Prefix = "DrSounds.Soulmate.App.";
    /// <summary>What belongs to Soulmate itself.</summary>
    public const string InternalPrefix = "DrSounds.Soulmate.Internal.";
    /// <summary>The package with the installer of Soulmate.</summary>
    public const string Application = InternalPrefix + "App";

    [GeneratedRegex(@"^DrSounds\.Soulmate\.App\.([A-Za-z_][A-Za-z0-9_]*)\.([A-Za-z_][A-Za-z0-9_]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern { get; }

    /// <summary>Reads an identifier, or returns null if it does not follow the pattern.</summary>
    public static PluginPackageId? TryParse(string id) =>
        // $ would allow a line break at the end.
        !id.EndsWith('\n') && Pattern.Match(id) is { Success: true } match ? new PluginPackageId(match.Groups[1].Value, match.Groups[2].Value) : null;

    public override string ToString() => $"{Prefix}{Vendor}.{App}";
}
