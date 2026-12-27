using Velopack;

namespace SystemMania;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Must run first: handles the installer's install / update / uninstall hooks.
        VelopackApp.Build().Run();

        new App().Run();
    }
}
