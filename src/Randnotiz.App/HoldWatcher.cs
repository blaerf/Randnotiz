using System.Windows;
using System.Windows.Threading;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Uhr zu <see cref="PressAndHold"/>: meldet <see cref="Held"/>, wenn der Stift seit dem Aufsetzen
/// <see cref="PressAndHold.HoldTime"/> lang aufliegt und sich nie weiter als <see cref="PressAndHold.Tolerance"/> bewegt hat.
/// Die Uhr läuft mit niedriger Vorrangstufe: Schon eingetroffene Stiftbewegungen werden vorher ausgewertet,
/// ein Strich kann also nicht nachträglich als langer Druck gelten.</summary>
public sealed class HoldWatcher
{
    private readonly PressAndHold _hold = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = PressAndHold.HoldTime };
    private Point _at;

    /// <summary>Langer Druck erkannt; die Stelle ist die Aufsetzstelle.</summary>
    public event Action<Point>? Held;

    public HoldWatcher() => _timer.Tick += OnTick;

    public bool Armed => _hold.Armed;

    public void Start(Point at)
    {
        _at = at;
        _hold.Start(at.X, at.Y);
        _timer.Stop();
        _timer.Start();
    }

    public void Move(IEnumerable<Point> points)
    {
        foreach (var p in points)
            if (!_hold.Move(p.X, p.Y))
            {
                Stop();
                return;
            }
    }

    public void Stop()
    {
        _hold.Stop();
        _timer.Stop();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        _timer.Stop();
        if (!_hold.Armed) return;
        _hold.Stop();
        Held?.Invoke(_at);
    }
}
