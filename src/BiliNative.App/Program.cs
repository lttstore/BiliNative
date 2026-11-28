using Velopack;

namespace BiliNative.App;

/// <summary>
/// Entry point. Velopack runs first: it handles the install, update and uninstall hooks (and exits for them), and
/// applies an update downloaded during the previous session before the app starts.
/// </summary>
public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        VelopackApp.Build().Run();
        XamlGeneratedProgram.XamlGeneratedMain();
    }
}
