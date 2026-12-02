// Testet auf einem echten Windows-Gerät, welcher Weg direkte Handschrift in Textfeldern erlaubt.
// Jede Variante läuft in einem eigenen Prozess, weil sich die Stifttechnik von WPF nur beim Start wählen lässt.
// Das Programm liest und schreibt keine Notizen.
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace Randnotiz.HandwritingProbe;

/// <param name="PointerStack">Neue Stifttechnik von WPF statt der üblichen.</param>
/// <param name="Request">Direkte Handschrift ausdrücklich bei Windows anfordern.</param>
/// <param name="Sink">Windows sagt der App, wo geschrieben wird; die App nennt das Feld.</param>
/// <param name="NativeField">Ein Windows-Textfeld statt eines WPF-Textfelds.</param>
internal sealed record Variant(int Number, string Name, bool PointerStack = false, bool Request = false, bool Sink = false, bool NativeField = false);

internal static class Program
{
    private static readonly Variant[] Variants =
    [
        new(1, "Wie Randnotiz 0.4.0"),
        new(2, "Handschrift anfordern", Request: true),
        new(3, "Anfordern, App nennt das Feld", Request: true, Sink: true),
        new(4, "Windows-Textfeld, anfordern", Request: true, NativeField: true),
        new(5, "Neue Stifttechnik", PointerStack: true),
        new(6, "Neue Stifttechnik, anfordern", PointerStack: true, Request: true),
        new(7, "Neue Stifttechnik, App nennt das Feld", PointerStack: true, Request: true, Sink: true),
    ];

    [STAThread]
    private static void Main(string[] args)
    {
        var variant = args.Length > 0 ? Variants.FirstOrDefault(v => v.Number.ToString() == args[0]) : null;
        if (variant?.PointerStack == true) AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.EnablePointerSupport", true);
        new Application().Run(variant is null ? CreateMenu() : new ProbeWindow(variant));
    }

    private static Window CreateMenu()
    {
        var list = new StackPanel { Margin = new Thickness(24) };
        list.Children.Add(new TextBlock { Text = "Handschrift-Test für Randnotiz", FontSize = 28, FontWeight = FontWeights.SemiBold });
        list.Children.Add(new TextBlock { Text = "Öffne die Varianten nacheinander. Deine Notizen werden nicht angefasst.", FontSize = 18, Margin = new Thickness(0, 4, 0, 12), TextWrapping = TextWrapping.Wrap });
        foreach (var variant in Variants)
        {
            var button = new Button { Content = $"{variant.Number}   {variant.Name}", FontSize = 20, MinHeight = 60, Margin = new Thickness(0, 3, 0, 3), Padding = new Thickness(16, 4, 16, 4), HorizontalContentAlignment = HorizontalAlignment.Left };
            button.Click += (_, _) => Process.Start(Environment.ProcessPath!, variant.Number.ToString());
            list.Children.Add(button);
        }
        return new Window { Title = "Handschrift-Test", Width = 640, Height = 640, Content = list, WindowStartupLocation = WindowStartupLocation.CenterScreen };
    }
}
