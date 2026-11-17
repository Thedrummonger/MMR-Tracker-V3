using Avalonia.Controls;

namespace MMR_Tracker_Frontend;

internal static class FrontendInstanceCreation
{
    public static void ApplyUserPretLogic(MainInterface mainInterface)
    {
        var menu = mainInterface.FindControl<Avalonia.Controls.MenuItem>("NewToolStripMenuItem1");
        menu.Items.Clear();
        foreach (var pack in mainInterface.CoreTracker.InstalledPacks)
            menu.Items.Add(FrontendUtils.Menu(pack.Pack.Name, async () =>
            {
                if (await mainInterface.PromptSave()) await mainInterface.LoadCorePack(pack.Path);
            }));
        var fromFile = new Avalonia.Controls.MenuItem { Header = "From Logic Pack File" };
        fromFile.Click += mainInterface.NewToolStripMenuItem1_Click;
        menu.Items.Add(fromFile);
    }
}
