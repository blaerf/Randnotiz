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
        try
        {
            RestoreSession.RecoverAfterCrash(DataRoot);
            // Danach: Ein angefangener Papierkorbübergang wird nach dem Zustand der Notizen abgeschlossen oder zurückgenommen.
            Trash.Recover(new NoteStore(DataRoot));
        }
        catch (RandnotizException problem)
        {
            MessageBox.Show(problem.Message, "Randnotiz", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }
        var window = new MainWindow(new NoteStore(DataRoot));
        MainWindow = window;
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            MessageBox.Show(ErrorText(window.TryFlush(), args.Exception.Message), "Randnotiz", MessageBoxButton.OK, MessageBoxImage.Error);
        };
        SessionEnding += (_, _) => window.PrepareSessionEnd();
        window.Show();
    }

    /// <summary>Nennt „gespeichert“ nur, wenn eine Notiz offen war und das Speichern gelang.</summary>
    public static string ErrorText(FlushResult result, string detail) => "Es ist ein Fehler aufgetreten." + result switch
    {
        FlushResult.Saved => " Deine Notiz wurde gespeichert.",
        FlushResult.Failed => " Die letzten Änderungen konnten nicht gespeichert werden.",
        _ => "",
    } + "\n\n" + detail;
}
