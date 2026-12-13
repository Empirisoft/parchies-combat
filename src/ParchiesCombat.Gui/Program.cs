namespace ParchiesCombat.Gui;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(justUpdated: args.Contains("--updated"), minimized: args.Contains("--minimized")));
    }
}
