using System.Collections.ObjectModel;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Microsoft.UI;
using Windows.UI;

namespace Crypto.Widget;

public sealed partial class MainWindow : Window
{
    private static readonly string Api = (Environment.GetEnvironmentVariable("CRYPTOPULSE_API") ?? "http://localhost:5080").TrimEnd('/');
    private static readonly string Web = Environment.GetEnvironmentVariable("CRYPTOPULSE_WEB") ?? "http://localhost:4200";
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(5);
    private static readonly HttpClient Http = new() { BaseAddress = new Uri(Api + "/"), Timeout = TimeSpan.FromSeconds(10) };
    private static readonly SolidColorBrush Green = new(Color.FromArgb(255, 0x34, 0xD3, 0x99));
    private static readonly SolidColorBrush Red = new(Color.FromArgb(255, 0xFB, 0x71, 0x85));

    private readonly ObservableCollection<CoinRow> _coins = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly HubConnection _prices;
    private readonly HubConnection _bot;
    private WidgetSettings _settings = WidgetSettings.Load();

    public MainWindow()
    {
        InitializeComponent();
        CoinList.ItemsSource = _coins;
        ConfigureWindow();

        _prices = BuildHub("hubs/prices");
        _bot = BuildHub("hubs/bot");
        _prices.On<PriceSnapshot[]>("prices", s => Ui(() => CoinRow.Apply(_coins, s)));
        _bot.On<BotStatus>("status", s => Ui(() => ShowBot(s)));
        _prices.Reconnecting += ex => { Ui(() => SetLive(false)); return Task.CompletedTask; };
        _prices.Reconnected += ex => { Ui(() => SetLive(true)); return Task.CompletedTask; };
        _prices.Closed += ex => { Ui(() => SetLive(false)); _ = Connect(_prices); return Task.CompletedTask; };
        _bot.Closed += ex => { _ = Connect(_bot); return Task.CompletedTask; };

        _ = Connect(_prices, initial: () => Load("api/prices", (PriceSnapshot[] s) => CoinRow.Apply(_coins, s)), onUp: () => SetLive(true));
        _ = Connect(_bot, initial: () => Load("api/bot", (BotStatus s) => ShowBot(s)));
        _ = FxLoop();
    }

    private HubConnection BuildHub(string path) =>
        new HubConnectionBuilder().WithUrl($"{Api}/{path}").WithAutomaticReconnect().Build();

    private void Ui(Action a) => DispatcherQueue.TryEnqueue(() => a());

    /// <summary>Retries every 5 s until the API is up; never throws or shows a dialog.</summary>
    private async Task Connect(HubConnection hub, Func<Task>? initial = null, Action? onUp = null)
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await hub.StartAsync(_cts.Token);
                Ui(() => onUp?.Invoke());
                if (initial is not null) await initial();
                return;
            }
            catch
            {
                try { await Task.Delay(Retry, _cts.Token); } catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task Load<T>(string path, Action<T> show)
    {
        try
        {
            var v = await Http.GetFromJsonAsync<T>(path, Json.Options, _cts.Token);
            if (v is not null) Ui(() => show(v));
        }
        catch { /* the hub will push the same data once it is up */ }
    }

    private async Task FxLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            var ok = false;
            try
            {
                var fx = await Http.GetFromJsonAsync<FxRate>("api/fx/usd-mxn", Json.Options, _cts.Token);
                if (fx is not null)
                {
                    ok = true;
                    Ui(() => { FxRateText.Text = Formatting.Fx(fx.Rate); FxDateText.Text = $"BCE · {fx.Date}"; });
                }
            }
            catch { }
            try { await Task.Delay(ok ? TimeSpan.FromHours(1) : TimeSpan.FromSeconds(30), _cts.Token); } catch (OperationCanceledException) { return; }
        }
    }

    private void SetLive(bool live)
    {
        Led.Fill = live ? Green : Red;
        ConnText.Text = live ? "En vivo" : "Sin conexión";
    }

    private void ShowBot(BotStatus s)
    {
        BotState.Text = Formatting.BotState(s.State);
        BotState.Foreground = s.State == "running" ? Green : (Brush)Application.Current.Resources["SoftTextBrush"];
        if (s.Symbol is null)
        {
            BotInfo.Text = BotCapital.Text = BotReturn.Text = "—";
            BotTrades.Text = "";
            return;
        }
        BotInfo.Text = $"{s.StrategyName} · {s.Symbol} · {s.Interval}";
        BotCapital.Text = $"Capital {Formatting.Money(s.Equity)}";
        var ret = s.Metrics?.TotalReturnPct;
        BotReturn.Text = $"{Formatting.Arrow(ret)} {Formatting.Pct(ret)}".Trim();
        BotReturn.Foreground = ret switch { > 0 => Green, < 0 => Red, _ => (Brush)Application.Current.Resources["SoftTextBrush"] };
        BotTrades.Text = $"Operaciones: {s.Metrics?.Trades ?? 0}";
    }

    private async void OpenDashboard_Click(object sender, RoutedEventArgs e)
    {
        try { await Windows.System.Launcher.LaunchUriAsync(new Uri(Web)); } catch { }
    }

    private void Pin_Click(object sender, RoutedEventArgs e) => SetPinned(PinButton.IsChecked == true);

    private void SetPinned(bool pinned)
    {
        if (AppWindow.Presenter is OverlappedPresenter p) p.IsAlwaysOnTop = pinned;
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);

    private void ConfigureWindow()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var scale = GetDpiForWindow(hwnd) / 96.0;
        if (AppWindow.Presenter is OverlappedPresenter p) p.IsMaximizable = false;
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            // The default title bar stays white regardless of the app theme.
            var t = AppWindow.TitleBar;
            Color bg = Color.FromArgb(255, 0x0C, 0x09, 0x15), hover = Color.FromArgb(255, 0x1D, 0x16, 0x33), soft = Color.FromArgb(255, 0xA7, 0x8B, 0xFA);
            t.BackgroundColor = t.ButtonBackgroundColor = t.InactiveBackgroundColor = t.ButtonInactiveBackgroundColor = bg;
            t.ForegroundColor = t.ButtonForegroundColor = Colors.White;
            t.InactiveForegroundColor = t.ButtonInactiveForegroundColor = soft;
            t.ButtonHoverBackgroundColor = hover; t.ButtonHoverForegroundColor = Colors.White;
            t.ButtonPressedBackgroundColor = hover; t.ButtonPressedForegroundColor = Colors.White;
        }
        AppWindow.Resize(new SizeInt32((int)(_settings.Width * scale), (int)(_settings.Height * scale)));
        // Saved position may belong to a monitor that is gone: only restore it if it lands on a display.
        var pos = new PointInt32(_settings.X, _settings.Y);
        if (_settings.X >= 0 && DisplayArea.GetFromPoint(pos, DisplayAreaFallback.None) is not null) AppWindow.Move(pos);
        PinButton.IsChecked = _settings.Pinned;
        SetPinned(_settings.Pinned);
        AppWindow.Closing += (_, _) =>
        {
            _cts.Cancel();
            _settings = new WidgetSettings(AppWindow.Position.X, AppWindow.Position.Y,
                (int)(AppWindow.Size.Width / scale), (int)(AppWindow.Size.Height / scale), PinButton.IsChecked == true);
            _settings.Save();
        };
    }
}
