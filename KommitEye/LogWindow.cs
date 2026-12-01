using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace KommitEye;

public sealed class LogWindow : Window
{
    private readonly System.Windows.Controls.Button _clear = new()
    {
        Margin = new Thickness(8), Padding = new Thickness(12, 5, 12, 5),
        HorizontalAlignment = System.Windows.HorizontalAlignment.Right
    };
    public event Action? ClearRequested;
    public event Action? HistoryRequested;
    public event Action? LegacyRequested;
    private readonly System.Windows.Controls.TextBox _text = new()
    {
        IsReadOnly = true, AcceptsReturn = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    public LogWindow(bool actions = true)
    {
        Style = (Style)FindResource(typeof(Window));
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/app.ico"));
        Width = 900;
        Height = 420;
        MinWidth = 420;
        MinHeight = 220;
        var panel = new DockPanel();
        var history = new System.Windows.Controls.Button { Content = Services.Localization.Text("Review history / Model performance", "История ревью / Статистика моделей"), Margin = new Thickness(8), HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        history.Click += (_, _) => HistoryRequested?.Invoke();
        DockPanel.SetDock(history, Dock.Top);
        panel.Children.Add(history);
        var legacy = new System.Windows.Controls.Button { Content = Services.Localization.Text("Legacy shared logs / Git outside reviews", "Старые общие логи / Git вне ревью"), Margin = new Thickness(8), HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        legacy.Click += (_, _) => LegacyRequested?.Invoke();
        DockPanel.SetDock(legacy, Dock.Top); panel.Children.Add(legacy);
        DockPanel.SetDock(_clear, Dock.Top);
        panel.Children.Add(_clear);
        if (!actions) { history.Visibility = Visibility.Collapsed; legacy.Visibility = Visibility.Collapsed; _clear.Visibility = Visibility.Collapsed; }
        panel.Children.Add(_text);
        Content = panel;
        _clear.Click += (_, _) => ClearRequested?.Invoke();
        ApplyLanguage();
        Loaded += (_, _) => Dispatcher.BeginInvoke(() => _text.ScrollToEnd(), System.Windows.Threading.DispatcherPriority.Loaded);
        var latest = new System.Windows.Controls.Button { Content = Services.Localization.Text("Latest entries", "К последним"), Margin = new Thickness(8) };
        latest.Click += (_, _) => _text.ScrollToEnd();
        DockPanel.SetDock(latest, Dock.Bottom);
        panel.Children.Insert(0, latest);
    }

    public void ApplyLanguage()
    {
        _clear.Content = Services.Localization.Text("Clear log", "Очистить лог");
        _clear.ToolTip = Services.Localization.Text(
            "Delete the detailed log and its rotated history. Reports and the journal are kept.",
            "Удалить подробный лог и его архив. Отчёты и журнал сохраняются.");
    }

    public void SetText(string text)
    {
        LogTextView.Update(_text, text);
    }
}
