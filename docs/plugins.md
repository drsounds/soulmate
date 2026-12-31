# Plugins

Plugins are .NET libraries that extend the window of Soulmate with panels, commands, and toolbars. They are not the same as
[extensions](extensions.md), which are written for VS Code and mostly teach the editor about languages.

## Install a plugin

1. Choose *Tools > Open Plugins Folder*. It is `%APPDATA%\Soulmate\Plugins`, or `Plugins` in the folder of `--user-data-dir`.
2. Copy the .dll file there. A plugin with several files goes into a folder with the name of its .dll file, such as
   `MyPlugin\MyPlugin.dll`.
3. Start Soulmate again.

*Tools > Preferences* turns plugins on and off. If one could not be loaded, the *Plugins* channel of the Output pane says why, and
the others still work.

Plugins are not isolated and can do everything that you can do. Only install those that you trust.

## Write a plugin

[samples/Soulmate.Statistics](https://github.com/drsounds/soulmate/tree/main/samples/Soulmate.Statistics) is a complete plugin that
counts the words of the active file. It has three parts:

```csharp
public sealed class StatisticsPlugin : WFCPlugin
{
    public override string Id => "soulmate.samples.statistics";
    protected override void OnActivate(WFCAspectContext context) => context.Register(new StatisticsFeature());
}

public sealed class StatisticsFeature() : PanelFeature("Statistics", SideBar.Secondary)
{
    protected override WFCDockablePane CreatePanel(MainFrame main) => new StatisticsPane(main);
}

public sealed class StatisticsPane : IdePane { /* The controls */ }
```

- `WFCPlugin` is what Soulmate looks for. The class has to be public, with a constructor without parameters.
- `PanelFeature` adds a panel to `SideBar.Primary` or `SideBar.Secondary`, and a command for it to the *View* menu. The user can move
  the panel anywhere, also between the files, and Soulmate remembers where.
- `MainFrame.ShowPanel`, `IsPanelVisible`, and `MovePanel` show and move a panel. `ShowPane` and `DockSide` of `WFCDockablePane` have
  no effect on it.
- `IdePane` is a panel in the colors of the theme. `Main` is the window, with the active editor and the commands. `Ide` has the
  workspace, the settings, and the events `ActiveChanged` and `DocumentChanged`.

A plugin can also register any `WFCFeature` of [WFC](https://github.com/drsounds/wfc), for example to add a toolbar.

Build the example, and copy it to the folder of the plugins:

```powershell
dotnet build samples/Soulmate.Statistics
New-Item -ItemType Directory -Force "$env:APPDATA\Soulmate\Plugins"
Copy-Item samples/Soulmate.Statistics/bin/Debug/net10.0-windows/Soulmate.Statistics.dll "$env:APPDATA\Soulmate\Plugins"
```

The interface for plugins can still change between versions of Soulmate.
