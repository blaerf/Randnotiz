using System.ComponentModel;
using System.Windows.Media.Imaging;
using Randnotiz.Core;

namespace Randnotiz.App;

/// <summary>Eine Seite in der Seitenleiste des Editors. Die Vorschau entsteht erst, wenn sie zu sehen ist.</summary>
public sealed class PageItem(NotePage page) : INotifyPropertyChanged
{
    public const double PreviewWidth = 104;
    private BitmapSource? _preview;
    private int _number;

    public event PropertyChangedEventHandler? PropertyChanged;
    public NotePage Page { get; } = page;
    public string Name => "Seite " + Number;
    public double PreviewHeight { get; } = PreviewWidth * page.Height / page.Width;
    /// <summary>true, wenn die Vorschau fehlt oder nicht mehr zur Seite passt.</summary>
    public bool IsOutdated { get; set; } = true;

    public int Number
    {
        get => _number;
        set
        {
            _number = value;
            Notify(nameof(Number));
            Notify(nameof(Name));
        }
    }

    public BitmapSource? Preview
    {
        get => _preview;
        set
        {
            _preview = value;
            Notify(nameof(Preview));
        }
    }

    private void Notify(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
