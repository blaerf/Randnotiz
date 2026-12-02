using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Randnotiz.HandwritingProbe;

/// <summary>Ein Textfeld, eine Zeichenfläche und ein Protokoll für genau eine Variante.</summary>
internal sealed class ProbeWindow : Window
{
    private readonly Variant _variant;
    private readonly TextBox? _field;
    private readonly TextBlock _protocol = new() { FontSize = 16, TextWrapping = TextWrapping.Wrap };
    private readonly List<string> _facts = [];
    private readonly Dictionary<string, int> _counts = [];
    private object? _threadManager, _sink; // bleiben am Leben, solange das Fenster offen ist

    public ProbeWindow(Variant variant)
    {
        _variant = variant;
        Title = $"Variante {variant.Number}: {variant.Name}";
        (Width, Height) = (900, 760);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var panel = new DockPanel { Margin = new Thickness(24) };
        FrameworkElement input;
        if (variant.NativeField) input = new NativeField { Height = 80 };
        else
        {
            _field = new TextBox { FontSize = 28, MinHeight = 80, Padding = new Thickness(10), VerticalContentAlignment = VerticalAlignment.Center };
            _field.PreviewStylusDown += (_, e) => Count("Stift im Feld" + (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch ? " (Finger)" : ""));
            _field.TextChanged += (_, _) => Count("Text geändert");
            input = _field;
        }
        var ink = new InkCanvas { Background = Brushes.Ivory, Height = 220 };
        AddTop(panel, Caption("1. Hier ohne vorher zu tippen direkt ein Wort schreiben:"));
        AddTop(panel, input);
        AddTop(panel, Caption("2. Hier schnell zeichnen. Folgt die Linie dem Stift, und wirkt der Druck?"));
        AddTop(panel, new Border { BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Child = ink });
        AddTop(panel, Caption("Protokoll (bitte fotografieren):"));
        panel.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _protocol });
        Content = panel;
        ContentRendered += (_, _) => Prepare();
    }

    private static void AddTop(DockPanel panel, UIElement element)
    {
        DockPanel.SetDock(element, Dock.Top);
        panel.Children.Add(element);
    }

    private static TextBlock Caption(string text) => new() { Text = text, FontSize = 19, Margin = new Thickness(0, 12, 0, 4), TextWrapping = TextWrapping.Wrap };

    private void Prepare()
    {
        _facts.Add($"Variante {_variant.Number}, Windows {Environment.OSVersion.Version}, .NET {Environment.Version}");
        _facts.Add("Stifttechnik: " + PenTechnology());
        try { Connect(); }
        catch (Exception e) { _facts.Add($"Fehler: {e.GetType().Name} 0x{e.HResult:X8} {e.Message}"); }
        ShowProtocol();
    }

    private void Connect()
    {
        _threadManager = TextServices.GetThreadManager();
        if (_threadManager is not ITfHandwriting handwriting)
        {
            _facts.Add("Schnittstelle für direkte Handschrift: nicht vorhanden");
            return;
        }
        _facts.Add("Zustand am Anfang: " + ReadState(handwriting));
        if (_variant.Request) _facts.Add($"Anfordern: 0x{handwriting.SetHandwritingState(HandwritingState.Enabled):X8}");
        if (_variant.Sink && _field is not null)
        {
            _sink = new FieldSink(_field, Count);
            var iid = typeof(ITfHandwritingSink).GUID;
            _facts.Add($"App nennt das Feld: 0x{((ITfSource)_threadManager).AdviseSink(in iid, _sink, out _):X8}");
        }
        _facts.Add("Zustand danach: " + ReadState(handwriting));
    }

    private static string ReadState(ITfHandwriting handwriting)
    {
        var result = handwriting.GetHandwritingState(out var state);
        return result == 0 ? state.ToString() : $"0x{result:X8}";
    }

    /// <summary>Nur zur Anzeige; WPF bietet dafür keine öffentliche Eigenschaft.</summary>
    private static string PenTechnology()
    {
        var logic = typeof(Stylus).Assembly.GetType("System.Windows.Input.StylusLogic");
        var current = logic?.GetProperty("CurrentStylusLogic", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null);
        return current?.GetType().Name ?? "keine";
    }

    private void Count(string what)
    {
        _counts[what] = _counts.GetValueOrDefault(what) + 1;
        ShowProtocol();
    }

    private void ShowProtocol()
        => _protocol.Text = string.Join('\n', _facts) + "\n" + string.Join(", ", _counts.Select(c => $"{c.Key}: {c.Value}"));
}

/// <summary>Nennt Windows das Textfeld als Ziel, wenn der Stift in seiner Nähe aufsetzt.</summary>
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class FieldSink(TextBox field, Action<string> count) : ITfHandwritingSink
{
    private const int Ok = 0;

    public int DetermineProximateHandwritingTarget(object args)
    {
        var request = (ITfDetermineProximateHandwritingTargetArgs)args;
        request.GetPointerTargetInfo(out _, out var point, out var threshold);
        var isNear = FieldArea(threshold).Contains(new Point(point.X, point.Y));
        count(isNear ? "Windows fragt (am Feld)" : "Windows fragt (woanders)");
        return request.SetResponse(isNear ? TargetResponse.Proximate : TargetResponse.None);
    }

    public int FocusHandwritingTarget(object args)
    {
        var request = (ITfFocusHandwritingTargetArgs)args;
        request.GetPointerTargetInfo(out _, out var area, out var threshold);
        var written = new Rect(new Point(area.Left, area.Top), new Point(area.Right, area.Bottom));
        var isField = FieldArea(threshold).IntersectsWith(written);
        if (isField) field.Focus();
        count(isField ? "Windows schreibt ins Feld" : "Windows schreibt woanders");
        request.SetResponse(isField ? FocusResponse.Focused : FocusResponse.None);
        return Ok;
    }

    private Rect FieldArea(NativeSize threshold)
    {
        var area = new Rect(field.PointToScreen(new Point()), field.PointToScreen(new Point(field.ActualWidth, field.ActualHeight)));
        area.Inflate(threshold.Width, threshold.Height);
        return area;
    }
}

/// <summary>Ein gewöhnliches Windows-Textfeld in einem WPF-Fenster.</summary>
internal sealed class NativeField : HwndHost
{
    private const int Child = 0x40000000, Visible = 0x10000000, Border = 0x00800000, TabStop = 0x00010000;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(int exStyle, string className, string text, int style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint window);

    protected override HandleRef BuildWindowCore(HandleRef parent)
        => new(this, CreateWindowEx(0, "EDIT", "", Child | Visible | Border | TabStop, 0, 0, 100, 40, parent.Handle, 0, 0, 0));

    protected override void DestroyWindowCore(HandleRef window) => DestroyWindow(window.Handle);
}
