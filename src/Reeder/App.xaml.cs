using System.IO;
using System.Windows;
using Reeder.Core;

namespace Reeder;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, x) => { MessageBox.Show("Something went wrong, but Reeder can carry on.\n\n" + x.Exception.Message, "Reeder", MessageBoxButton.OK, MessageBoxImage.Warning); x.Handled = true; };
        // Reeder.exe --dump <file> <out.txt>: write what Reeder sees as text, without a window.
        if (e.Args is ["--dump", var file, var outFile])
        {
            File.WriteAllText(outFile, Dump.Text(Analyzer.Analyze(Source.FromPath(file))));
            Shutdown(); return;
        }
        // Reeder.exe --shot <file> <out.png> [tab]: render the window to a picture (used for testing the layout).
        if (e.Args is ["--shot", var f2, var png, .. var rest]) { Ui.MainWindow.Shot(f2, png, rest.Length > 0 ? int.Parse(rest[0]) : 0); return; }
        new Ui.MainWindow(e.Args.FirstOrDefault()).Show();
    }

    protected override void OnExit(ExitEventArgs e) { Temp.Cleanup(); base.OnExit(e); }
}
