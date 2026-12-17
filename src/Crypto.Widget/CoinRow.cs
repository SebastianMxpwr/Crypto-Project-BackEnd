using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Crypto.Widget;

public sealed class CoinRow(string id) : INotifyPropertyChanged
{
    private static readonly SolidColorBrush Up = new(Color.FromArgb(255, 0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush Down = new(Color.FromArgb(255, 0xFB, 0x71, 0x85));
    private static readonly SolidColorBrush Flat = new(Color.FromArgb(255, 0xA7, 0x8B, 0xFA));

    public string Id { get; } = id;
    public string Symbol { get; private set; } = "";
    public string Price { get; private set; } = "—";
    public string Change { get; private set; } = "—";
    public Brush ChangeBrush { get; private set; } = Flat;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Set(PriceSnapshot s)
    {
        Symbol = s.Symbol;
        Price = Formatting.Price(s.PriceUsd);
        Change = Formatting.Change(s.Change24hPct);
        ChangeBrush = s.Change24hPct switch { > 0 => Up, < 0 => Down, _ => Flat };
        PropertyChanged?.Invoke(this, new(string.Empty));
    }

    /// <summary>Updates rows in place (no list flicker) and appends coins it has not seen.</summary>
    public static void Apply(ObservableCollection<CoinRow> rows, IEnumerable<PriceSnapshot> snapshot)
    {
        foreach (var s in snapshot)
        {
            var row = rows.FirstOrDefault(r => r.Id == s.Id);
            if (row is null) rows.Add(row = new CoinRow(s.Id));
            row.Set(s);
        }
    }
}
