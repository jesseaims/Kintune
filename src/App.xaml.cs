using System.Windows;

namespace Kintune;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        LocalStore.MoveFrom("Riascolti");
        base.OnStartup(e);
    }
}
