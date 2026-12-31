using DrSounds.Soulmate.App.DrSounds.Statistics.Feature.Panel;
using DrSounds.WFC;
using Soulmate;

namespace DrSounds.Soulmate.App.DrSounds.Statistics
{
    /// <summary>What Soulmate looks for in the .dll file. The user can turn it off in Tools > Preferences.</summary>
    public sealed class StatisticsPlugin : WFCPlugin
    {
        public StatisticsPlugin()
        {
            Title = "Statistics";
            Description = "Counts the lines, words, and characters of the active file.";
        }

        // The choices of the user are saved with this, so it must stay the same.
        public override string Id => "DrSounds.Soulmate.App.DrSounds.Statistics";

        protected override void OnActivate(WFCAspectContext context) => context.Register(new StatisticsFeature());
    }
}

namespace DrSounds.Soulmate.App.DrSounds.Statistics.Feature.Panel
{
    /// <summary>Adds the panel to the secondary side bar, and a command to the View menu.</summary>
    public sealed class StatisticsFeature() : PanelFeature("Statistics", SideBar.Secondary)
    {
        public override string Id => "DrSounds.Soulmate.App.DrSounds.Statistics.Feature.Panel";

        protected override WFCDockablePane CreatePanel(MainFrame main) => new StatisticsPane(main);
    }

    /// <summary>The panel. An IdePane has the colors of the theme, and gives access to the editor.</summary>
    public sealed class StatisticsPane : IdePane
    {
        private readonly Label label = new() { Dock = DockStyle.Fill, Padding = new Padding(8) };

        public StatisticsPane(MainFrame main) : base(main, "DrSounds.Soulmate.App.DrSounds.Statistics.Feature.Panel", "Statistics", "output")
        {
            Controls.Add(label);
            Ide.ActiveChanged += Count;
            Ide.DocumentChanged += Count;
            Count();
        }

        public string Result => label.Text;

        private void Count()
        {
            if (Main.ActiveTextDocument is not { } document)
            {
                label.Text = "No file is open.";
                return;
            }
            string text = document.CurrentText;
            label.Text = $"{document.Title}\n\nLines: {text.Split('\n').Length:N0}\nWords: {text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length:N0}\nCharacters: {text.Length:N0}";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Ide.ActiveChanged -= Count;
                Ide.DocumentChanged -= Count;
            }
            base.Dispose(disposing);
        }
    }
}
