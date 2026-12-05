using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Randnotiz.App.SelfTest;

/// <summary>Nachgebauter Stift für Tests ohne Stifttreiber. Er speist Rohdaten dort ein, wo sonst der
/// Treiber sie abliefert. Alles danach ist echtes WPF: Treffertest, Stylus-Ereignisse, Capture und
/// die Umwandlung in Mausklicks. WPF bietet dafür keine öffentliche Schnittstelle, deshalb Reflection.</summary>
internal sealed class FakePen : IDisposable
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private readonly int TabletId = 901, StylusId = 77;
    private readonly TabletDeviceType _type;
    /// <summary>Mit dieser Kennung markiert Windows Mausmeldungen, die von einem Stift stammen.</summary>
    private const uint MouseMessageFromPen = 0xFF515700;

    private static readonly Assembly Core = typeof(Stylus).Assembly;

    private readonly PresentationSource _source;
    private readonly object _logic, _penContext, _tabletImpl, _stylusImpl;
    private readonly List<TabletDevice> _tabletList;
    private readonly TabletDevice _tablet;
    /// <summary>Tablett nur während der eigenen Eingaben angemeldet (siehe Konstruktor).</summary>
    private readonly bool _onlyWhileSending;

    /// <param name="onlyWhileSending">true: Das Testtablett ist nur angemeldet, solange der Stift gerade etwas meldet.
    /// Öffnet WPF dazwischen ein neues Fenster (etwa einen Tooltip, der mit Fenstermanager beim Schweben erscheint),
    /// versucht es sonst, auch für das Testtablett Stiftkontexte anzulegen, und wirft in PenContexts.Enable.</param>
    /// <param name="type">Touch: ein Finger statt des Stifts (eigenes Tablett), etwa um zu prüfen, dass Finger nichts auslösen.</param>
    public FakePen(Window window, bool onlyWhileSending = false, TabletDeviceType type = TabletDeviceType.Stylus)
    {
        _onlyWhileSending = onlyWhileSending;
        _type = type;
        if (type == TabletDeviceType.Touch) (TabletId, StylusId) = (902, 78);
        _source = PresentationSource.FromVisual(window)!;
        _logic = GetStatic(WpfType("System.Windows.Input.StylusLogic"), "CurrentStylusLogic");
        if (_logic.GetType().Name != "WispLogic") throw new Exception("Unerwartete Stiftlogik: " + _logic.GetType());

        _tabletImpl = CreateTablet();
        _stylusImpl = Create("System.Windows.Input.StylusWisp.WispStylusDevice", _tabletImpl, "Teststift", StylusId, false, Create("System.Windows.Input.StylusButtonCollection", new List<StylusButton>()));
        var styluses = Array.CreateInstance(WpfType("System.Windows.Input.StylusDeviceBase"), 1);
        styluses.SetValue(_stylusImpl, 0);
        Set(_tabletImpl, "_stylusDeviceCollection", Create("System.Windows.Input.StylusDeviceCollection", styluses));

        _tabletList = (List<TabletDevice>)Get(Get(_logic, "WispTabletDevices")!, "TabletDevices")!;
        _tablet = (TabletDevice)Get(_tabletImpl, "TabletDevice")!;
        _tabletList.Add(_tablet);
        Set(_logic, "_inputEnabled", true);

        _penContext = CreatePenContext();
        if (_onlyWhileSending) _tabletList.Remove(_tablet);
    }

    /// <summary>Meldet den Stift wieder ab, damit spätere Tests nichts davon merken.</summary>
    public void Dispose()
    {
        Registered(LeaveRange);
        _tabletList.Remove(_tablet);
        Call(_logic, "UnregisterStylusDeviceCore", Get(_stylusImpl, "StylusDevice"));
        // Nur abschalten, wenn kein anderes Testgerät mehr da ist (ein Testfinger kann neben dem Teststift leben).
        if (_tabletList.Count == 0 && !_onlyWhileSending) Set(_logic, "_inputEnabled", false);
    }

    public void Down(Point windowPosition) => Send("Down", windowPosition, 600);
    public void Move(Point windowPosition) => Send("Move", windowPosition, 600);
    public void Up(Point windowPosition) => Send("Up", windowPosition, 0);
    public void Hover(Point windowPosition) => Send("InAirMove", windowPosition, 0);

    public void LeaveRange()
    {
        if ((bool)Get(_stylusImpl, "InRange")!) Send("OutOfRange", default, 0);
    }

    /// <summary>Meldet das Tablett für die Dauer einer Eingabe an, wenn es sonst abgemeldet ist.</summary>
    private void Registered(Action action)
    {
        Set(_logic, "_inputEnabled", true);
        if (!_onlyWhileSending || _tabletList.Contains(_tablet)) { action(); return; }
        _tabletList.Add(_tablet);
        try { action(); }
        finally { _tabletList.Remove(_tablet); }
    }

    /// <summary>Die Meldung „gezogen“, die Windows nach den ersten Millimetern eines Strichs schickt.</summary>
    public void DragGesture() => Registered(() =>
    {
        var report = Create("System.Windows.Input.RawStylusSystemGestureInputReport", InputMode.Foreground, Environment.TickCount,
            _source, _penContext, TabletId, StylusId, SystemGesture.Drag, 0, 0, 0);
        Call(_logic, "ProcessInputReport", report);
        Pump();
    });

    /// <summary>Die Mausmeldung, die Windows zusätzlich zum Aufsetzen des Stifts schickt.</summary>
    public void PressMessage(Point windowPosition) => Registered(() =>
    {
        var press = Enum.Parse(WpfType("System.Windows.Input.RawMouseActions"), "Button1Press");
        var extraInfo = new IntPtr(unchecked((int)(MouseMessageFromPen | StylusId)));
        var report = Create("System.Windows.Input.RawMouseInputReport", InputMode.Foreground, Environment.TickCount,
            _source, press, (int)windowPosition.X, (int)windowPosition.Y, 0, extraInfo);
        var args = (InputEventArgs)Create("System.Windows.Input.InputReportEventArgs", Mouse.PrimaryDevice, report);
        args.RoutedEvent = (RoutedEvent)GetStatic(typeof(InputManager), "PreviewInputReportEvent");
        InputManager.Current.ProcessInput(args);
        Pump();
    });

    /// <summary>Ein einzelner Tipp auf die Mitte eines Elements.</summary>
    public void Tap(FrameworkElement target)
    {
        TapAt(CenterOf(target));
    }

    /// <summary>Ein einzelner Tipp auf eine Stelle im Element.</summary>
    public void Tap(FrameworkElement target, Point inTarget) => TapAt(Position(target, inTarget));

    private void TapAt(Point windowPosition)
    {
        Hover(windowPosition);
        Down(windowPosition);
        PressMessage(windowPosition);
        Up(windowPosition);
    }

    private Point CenterOf(FrameworkElement target) => Position(target, new Point(target.ActualWidth / 2, target.ActualHeight / 2));

    /// <summary>Rechnet eine Stelle im Element in eine Stelle im Fensterinhalt um.</summary>
    public Point Position(FrameworkElement target, Point inTarget) => target.TransformToAncestor(_source.RootVisual).Transform(inTarget);

    private void Send(string action, Point position, int pressure) => Registered(() =>
    {
        var actions = Enum.Parse(WpfType("System.Windows.Input.RawStylusActions"), action);
        int[] packet = [(int)position.X, (int)position.Y, pressure];
        Call(_logic, "ProcessInput", actions, _penContext, TabletId, StylusId, packet, Environment.TickCount, _source);
        Pump();
    });

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private object CreateTablet()
    {
        // Ein Gerätepunkt entspricht genau einem Bildpunkt.
        var sizes = Create("System.Windows.Input.TabletDeviceSizeInfo", new Size(4000, 4000), new Size(4000, 4000));
        var info = Create("System.Windows.Input.TabletDeviceInfo");
        Set(info, "Id", TabletId);
        Set(info, "Name", _type == TabletDeviceType.Touch ? "Testbildschirm" : "Testtablett");
        Set(info, "SizeInfo", sizes);
        Set(info, "DeviceType", _type);
        Set(info, "StylusPointProperties", new ReadOnlyCollection<StylusPointProperty>(
            [StylusPointProperties.X, StylusPointProperties.Y, StylusPointProperties.NormalPressure]));
        Set(info, "PressureIndex", 2);

        // Der normale Konstruktor verlangt einen Treiber.
        var tablet = RuntimeHelpers.GetUninitializedObject(WpfType("System.Windows.Input.WispTabletDevice"));
        GC.SuppressFinalize(tablet);
        Set(tablet, "_tabletInfo", info);
        Set(tablet, "<TabletDevice>k__BackingField", Create("System.Windows.Input.TabletDevice", tablet));
        return tablet;
    }

    private object CreatePenContext()
    {
        var contexts = Call(_logic, "GetPenContextsFromHwnd", _source) ?? throw new Exception("Fenster nimmt keine Stifteingabe an");
        var context = Activator.CreateInstance(WpfType("System.Windows.Input.PenContext"), Any, null,
            [null, IntPtr.Zero, contexts, true, true, 1, IntPtr.Zero, TabletId, 0u], null)!;
        GC.SuppressFinalize(context);
        Set(context, "_stylusPointDescription", new StylusPointDescription());
        return context;
    }

    // --- Zugriff auf Interna von WPF ---

    private static Type WpfType(string name) => Core.GetType(name, true)!;
    private static object Create(string type, params object?[] args) => Activator.CreateInstance(WpfType(type), Any, null, args, null)!;

    private static object? Call(object target, string method, params object?[] args)
        => target.GetType().InvokeMember(method, Any | BindingFlags.InvokeMethod, null, target, args);

    private static object? Get(object target, string property) => FindMember(target.GetType(), type => type.GetProperty(property, Any | BindingFlags.DeclaredOnly), property).GetValue(target);
    private static void Set(object target, string field, object value) => FindMember(target.GetType(), type => type.GetField(field, Any | BindingFlags.DeclaredOnly), field).SetValue(target, value);

    private static object GetStatic(Type type, string name)
        => (type.GetProperty(name, Any)?.GetValue(null) ?? type.GetField(name, Any)?.GetValue(null))!;

    /// <summary>Sucht auch in Basisklassen; deren private Felder liefert GetField sonst nicht.</summary>
    private static T FindMember<T>(Type type, Func<Type, T?> lookup, string name) where T : class
    {
        for (var current = type; current is not null; current = current.BaseType)
            if (lookup(current) is { } member) return member;
        throw new MissingMemberException(type.FullName, name);
    }
}
