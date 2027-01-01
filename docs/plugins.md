# Plugins

Plugins are .NET libraries that extend the window of Soulmate with panels, commands, and toolbars. They are not the same as
[extensions](extensions.md), which are written for VS Code and mostly teach the editor about languages.

## Install a plugin

*Tools > Plugins* finds plugins on [NuGet](https://www.nuget.org/packages?q=DrSounds.Soulmate.App). *Available* lists them all, and
*Install* downloads the chosen one with everything that it needs, and starts it.

- When Soulmate starts, it looks for newer versions. *Updates* lists them. Windows does not let go of the files of a running plugin, so
  an update is used after the next start.
- *Uninstall* stops a plugin at once, and deletes its files at the next start.
- `soulmate.nuget.source` is the address of another NuGet server, or a folder with .nupkg files. `update.mode` turns the search for
  updates off. Both only count in the settings of the user.

*Tools > Preferences* turns plugins on and off. If one could not be loaded, the *Plugins* channel of the Output pane says why, and
the others still work.

A plugin that is not on NuGet can be copied by hand. *Tools > Open Plugins Folder* shows `%APPDATA%\Soulmate\Plugins`, or `Plugins` in
the folder of `--user-data-dir`. A .dll file goes directly there, and a plugin with several files into a folder with the name of its .dll
file, such as `MyPlugin\MyPlugin.dll`. It is there after the next start.

Plugins are not isolated and can do everything that you can do. Only install those that you trust. Anybody can
publish under any vendor name, so look at the owner, which the list shows after "by".

## Write a plugin

[samples/Soulmate.Statistics](https://github.com/drsounds/soulmate/tree/main/samples/Soulmate.Statistics) is a complete plugin that
counts the words of the active file. It has three parts:

```csharp
namespace DrSounds.Soulmate.App.DrSounds.Statistics
{
    public sealed class StatisticsPlugin : WFCPlugin
    {
        public override string Id => "DrSounds.Soulmate.App.DrSounds.Statistics";
        protected override void OnActivate(WFCAspectContext context) => context.Register(new StatisticsFeature());
    }
}

namespace DrSounds.Soulmate.App.DrSounds.Statistics.Feature.Panel
{
    public sealed class StatisticsFeature() : PanelFeature("Statistics", SideBar.Secondary)
    {
        protected override WFCDockablePane CreatePanel(MainFrame main) => new StatisticsPane(main);
    }

    public sealed class StatisticsPane : IdePane { /* The controls */ }
}
```

- `WFCPlugin` is what Soulmate looks for. The class has to be public, with a constructor without parameters.
- `PanelFeature` adds a panel to `SideBar.Primary` or `SideBar.Secondary`, and a command for it to the *View* menu. The user can move
  the panel anywhere, also between the files, and Soulmate remembers where.
- `MainFrame.ShowPanel`, `IsPanelVisible`, and `MovePanel` show and move a panel. `ShowPane` and `DockSide` of `WFCDockablePane` have
  no effect on it.
- `IdePane` is a panel in the colors of the theme. `Main` is the window, with the active editor and the commands. `Ide` has the
  workspace, the settings, and the events `ActiveChanged` and `DocumentChanged`.

A plugin can also register any `WFCFeature` of [WFC](https://github.com/drsounds/wfc), for example to add a toolbar.

### Project and file types

The `DrSounds.Soulmate.Core.Concept.Project` namespace contains `DocType`, `ProjectType`, `FileType`, and `ProjectConcept`.
A project type supplies its title, description, icon, category, default name, and a function that creates a map of relative file
paths to contents. A file type can supply text and a language ID, or a WFC document template whose `WFCDocument` and `WFCView`
implement a custom editor. Derive from the types to customize content creation.

During plugin activation, obtain the concept with `context.App.Concepts.GetFirst<ProjectConcept>()` and call
`concept.Register(context, type)` for each project or file type. These overloads remove contributions when the plugin is
deactivated. A file type with a WFC template also registers that template. The types appear under *File > New*.

Plugins can also call `AppearanceVisualStyles.Register(context, name, create)` to offer a `WFCVisualManager` in the appearance
dialog. Its registration is removed when the plugin is deactivated.

### Names

The package on NuGet, its main .dll file, and its namespace have the same name. Soulmate only finds and installs packages that follow
it:

| What | Name |
| --- | --- |
| A plugin | `DrSounds.Soulmate.App.<VendorId>.<AppId>` |
| A `WFCFeature` | `<plugin>.Feature.<FeatureId>` |
| A `WFCService` | `<plugin>[.Feature.<FeatureId>].Service.<ServiceId>` |
| A `WFCConcept` | `<plugin>[.Feature.<FeatureId>].Concept.<ConceptId>` |
| Another `WFCAspect` | `<plugin>[.Feature.<FeatureId>].Aspect.<AspectId>` |
| A part of Soulmate itself | `DrSounds.Soulmate.Internal.*`, with the same endings |

The two identifiers consist of letters, digits, and `_`, and do not begin with a digit.

### Try and publish it

Pack the example, and set `soulmate.nuget.source` to the folder to install it from there:

```powershell
dotnet pack samples/Soulmate.Statistics --output packages
```

To publish your own plugin, push its package to nuget.org with `dotnet nuget push`. The `lib` folder has to contain a .dll file with the
name of the package, for .NET 10 or earlier. Soulmate also installs the packages that it depends on, except for `DrSounds.WFC`, which is
already there. If the plugin needs a newer one, the user is asked to update Soulmate first.

The interface for plugins can still change between versions of Soulmate.
