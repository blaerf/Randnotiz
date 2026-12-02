using System.ComponentModel;
using System.Windows.Media.Imaging;

namespace Randnotiz.App;

/// <summary>Eine PDF-Seite in der Seitenauswahl.</summary>
public sealed class PickItem(int pageIndex) : INotifyPropertyChanged
{
    private BitmapSource? _preview;
    private bool _isSelected;

    public event PropertyChangedEventHandler? PropertyChanged;
    public int PageIndex { get; } = pageIndex;
    public string Name { get; } = "Seite " + (pageIndex + 1);
    public bool IsRequested { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            _isSelected = value;
            Notify(nameof(IsSelected));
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
