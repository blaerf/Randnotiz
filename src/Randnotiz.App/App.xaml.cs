using System.IO;
using System.Windows;
using Randnotiz.Core;

namespace Randnotiz.App;

public partial class App : Application
{
    private Mutex? _single;

    public static string DataRoot => Environment.GetEnvironmentVariable("RANDNOTIZ_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Randnotiz", "Notes");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Zwei Fenster auf demselben Datenbestand würden sich gegenseitig überschreiben.
        _single = new Mutex(true, @"Local\Randnotiz", out var first);
        if (!first)
        {
            MessageBox.Show("Randnotiz ist bereits geöffnet.", "Randnotiz");
            Shutdown();
            return;
        }
        var window = new MainWindow(new NoteStore(DataRoot));
        MainWindow = window;
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            var saved = window.TryFlush();
            MessageBox.Show("Es ist ein Fehler aufgetreten." + (saved ? " Deine Notiz wurde gespeichert." : " Die letzten Änderungen konnten nicht gespeichert werden.")
                            + "\n\n" + args.Exception.Message, "Randnotiz", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        SessionEnding += (_, _) => window.TryFlush();
        window.Show();
    }
}
