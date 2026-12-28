using System.Diagnostics;
using System.Globalization;
using System.Windows;

namespace Kintune;

public partial class App : Application
{
    private const string Updated = "--updated";

    /// <summary>Vero al primo avvio dopo un aggiornamento automatico.</summary>
    internal static bool JustUpdated { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args is [Updated, var id] && int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int previous))
        {
            JustUpdated = true;
            // La versione precedente finisce di salvare le scelte, poi si può eliminare.
            try
            {
                using var old = Process.GetProcessById(previous);
                old.WaitForExit(30_000);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        if (Environment.ProcessPath is { } exe) _ = Task.Run(() => UpdateFiles.Clean(exe));
        LocalStore.MoveFrom("Riascolti");
        base.OnStartup(e);
    }

    internal static void Launch(string exe) =>
        Process.Start(new ProcessStartInfo(exe, [Updated, Environment.ProcessId.ToString(CultureInfo.InvariantCulture)]))?.Dispose();
}
