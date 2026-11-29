using Velopack;

namespace BiliNative.App;

/// <summary>
/// Entry point. Velopack runs first: it handles the install, update and uninstall hooks (and exits for them). It does
/// not apply downloaded releases at startup: installing is up to the update prompt, which also discards a release the
/// person did not go on to install.
/// </summary>
public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        XamlGeneratedProgram.XamlGeneratedMain();
    }
}
