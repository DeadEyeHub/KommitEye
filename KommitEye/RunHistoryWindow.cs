using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using KommitEye.Services;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using DataGrid = System.Windows.Controls.DataGrid;
using TabControl = System.Windows.Controls.TabControl;
using Orientation = System.Windows.Controls.Orientation;
using Localization = KommitEye.Services.Localization;

namespace KommitEye;

public sealed class RunHistoryWindow : Window
{
    private readonly ReportStore _store;
    private readonly string _project;
    private readonly DataGrid _runs = Grid();
    private readonly TextBox _text = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new("Consolas"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 8) };
    private readonly TextBox _call = new() { MinWidth = 150, MaxLength = 100 };
    private readonly DataGrid _models = Grid(), _tools = Grid();
    private readonly DatePicker _from = new(), _to = new();
    private readonly ComboBox _modelA = new() { MinWidth = 180, MaxWidth = 280, DisplayMemberPath = "Label", SelectedValuePath = "Key" };
    private readonly ComboBox _modelB = new() { MinWidth = 180, MaxWidth = 280, DisplayMemberPath = "Label", SelectedValuePath = "Key" };
    private readonly CheckBox _paired = new() { VerticalAlignment = VerticalAlignment.Center };
    private int _selection;
    private long? _before;
    private string? _export;
    private long? _exportRun;
    private sealed record ModelOption(string? Key, string Label);
    private static string T(string en, string ru) => Localization.Text(en, ru);
    private static DataGrid Grid() => new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column, Margin = new(0, 8, 0, 8) };
    private static void Column(DataGrid grid, string label, string path) => grid.Columns.Add(new DataGridTextColumn
    {
        Header = label, Binding = new System.Windows.Data.Binding(path) { StringFormat = path.EndsWith("Ms") || path.EndsWith("PerRun") ? "N1" : null },
        Width = DataGridLength.Auto, MaxWidth = path == "Provider" ? 200 : 300
    });
    private static Button Action(string title, Func<Task> click)
    {
        var button = new Button { Content = title, Margin = new(4), Padding = new(10, 5, 10, 5) };
        button.Click += async (_, _) => { button.IsEnabled = false; try { await click(); } finally { button.IsEnabled = true; } };
        return button;
    }
    private async Task Guard(Func<Task> action)
    { try { await action(); } catch (Exception e) { _status.Text = T("Could not load data: ", "Не удалось загрузить данные: ") + e.Message; } }

    public RunHistoryWindow(ReportStore store, string project)
    {
        _store = store; _project = project;
        Title = T("Review history / Model performance", "История ревью / Статистика моделей");
        Width = 1120; Height = 780; MinWidth = 760; MinHeight = 520;
        Style = (Style)FindResource(typeof(Window));
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new(20) };
        DockPanel.SetDock(_status, Dock.Bottom); root.Children.Add(_status);
        var tabs = new TabControl(); root.Children.Add(tabs); Content = root;
        var history = new DockPanel();
        var toolbar = new WrapPanel(); DockPanel.SetDock(toolbar, Dock.Top); history.Children.Add(toolbar);
        toolbar.Children.Add(Action(T("Refresh", "Обновить"), () => Guard(async () => { _before = null; await LoadRuns(); })));
        toolbar.Children.Add(Action(T("Older runs", "Предыдущие запуски"), () => Guard(async () => {
            if (_runs.ItemsSource is IReadOnlyList<ReviewRun> runs && runs.Count > 0) _before = runs[^1].Id;
            await LoadRuns();
        })));
        toolbar.Children.Add(new TextBlock { Text = "call_id", VerticalAlignment = VerticalAlignment.Center, Margin = new(12, 0, 8, 0) });
        System.Windows.Automation.AutomationProperties.SetName(_call, "call_id"); toolbar.Children.Add(_call);
        toolbar.Children.Add(Action(T("Find call", "Найти вызов"), () => Guard(async () => {
            var id = _call.Text.Trim(); var generation = ++_selection; _exportRun = null;
            var call = await Task.Run(() => _store.ToolCall(id));
            if (generation != _selection) return;
            _export = call is null ? null : JsonSerializer.Serialize(call, new JsonSerializerOptions { WriteIndented = true });
            _text.Text = _export ?? T("Call not found or details expired.", "Вызов не найден или подробности удалены по сроку хранения.");
            _text.ScrollToHome();
        })));
        toolbar.Children.Add(Action(T("Save full log…", "Сохранить полный лог…"), () => Guard(async () => {
            var full = _exportRun is { } runId ? await Task.Run(() => _store.RunLogText(runId)) : _export;
            if (full is not null)
            {
                var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "review.log", Filter = "Log|*.log" };
                if (dialog.ShowDialog(this) == true) System.IO.File.WriteAllText(dialog.FileName, full);
            }
        })));
        toolbar.Children.Add(Action(T("Latest entries", "К последним"), () => { _text.ScrollToEnd(); return Task.CompletedTask; }));
        Column(_runs, "Run ID", "Id"); Column(_runs, T("Commit", "Коммит"), "ShortSha"); Column(_runs, T("Model", "Модель"), "Model");
        Column(_runs, T("Started", "Начало"), "StartedLabel"); Column(_runs, T("Status", "Статус"), "StatusLabel"); Column(_runs, T("Log", "Лог"), "DetailsLabel");
        var body = new System.Windows.Controls.Grid(); body.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) }); body.RowDefinitions.Add(new() { Height = new GridLength(2, GridUnitType.Star) });
        body.Children.Add(_runs); System.Windows.Controls.Grid.SetRow(_text, 1); body.Children.Add(_text); history.Children.Add(body);
        _runs.SelectionChanged += async (_, _) => await Guard(async () => {
            var generation = ++_selection;
            if (_runs.SelectedItem is not ReviewRun run) return;
            _status.Text = $"run={run.Id} | {run.Status}";
            var log = run.DetailsRetained ? await Task.Run(() => _store.DetailTail(null, run.Id)) : "";
            if (generation != _selection) return;
            _export = log;
            _exportRun = run.DetailsRetained ? run.Id : null;
            _text.Text = run.DetailsRetained ? log : T("Detailed log expired or was cleared. The report and statistics are retained.", "Подробный лог удалён по лимиту или вручную. Отчёт и статистика сохранены.");
            _text.UpdateLayout(); _text.ScrollToEnd();
        });
        tabs.Items.Add(new TabItem { Header = T("Runs and logs", "Запуски и логи"), Content = history });

        var stats = new DockPanel(); var filters = new WrapPanel(); DockPanel.SetDock(filters, Dock.Top); stats.Children.Add(filters);
        void Field(string name, FrameworkElement control) { var panel = new StackPanel { Margin = new(4) }; panel.Children.Add(new TextBlock { Text = name }); panel.Children.Add(control); filters.Children.Add(panel); }
        Field(T("From", "С даты"), _from); Field(T("Through", "По дату"), _to);
        Field(T("Model A / configuration", "Модель A / конфигурация"), _modelA); Field(T("Model B / configuration", "Модель B / конфигурация"), _modelB);
        _paired.Content = T("Same commits only", "Только одинаковые коммиты"); filters.Children.Add(_paired);
        filters.Children.Add(Action(T("Compare", "Сравнить"), () => Guard(LoadStats)));
        var note = new TextBlock { Text = T("Times: completed reviews only. Same-commit mode uses the latest attempt per configuration. Select a model for tool statistics. Missing usage is shown separately.", "Время: только завершённые ревью. На одинаковых коммитах сравнивается последняя попытка каждой конфигурации. Выберите модель для статистики инструментов. Неполные данные токенов указаны отдельно."), TextWrapping = TextWrapping.Wrap, Margin = new(4, 8, 4, 8) };
        DockPanel.SetDock(note, Dock.Top); stats.Children.Add(note);
        Column(_models, T("Model / configuration", "Модель / конфигурация"), "ModelLabel"); Column(_models, T("Provider", "Провайдер"), "Provider"); Column(_models, T("Runs", "Ревью"), "Runs");
        Column(_models, T("Completed", "Завершено"), "Completed"); Column(_models, T("Failed", "Ошибки"), "Failed"); Column(_models, T("Canceled", "Отмены"), "Canceled"); Column(_models, T("Skipped", "Пропуски"), "Skipped");
        Column(_models, T("Median, ms", "Медиана, мс"), "MedianMs"); Column(_models, "p95, ms", "P95Ms");
        Column(_models, T("Tokens / review", "Токены / ревью"), "TokensPerRun"); Column(_models, T("Calls / review", "Вызовы / ревью"), "CallsPerRun"); Column(_models, T("Input tokens", "Входные токены"), "InputTokens");
        Column(_models, T("Output tokens", "Выходные токены"), "OutputTokens"); Column(_models, T("Total tokens", "Всего токенов"), "TotalTokens"); Column(_models, T("Missing usage", "Неполные usage"), "MissingUsage");
        Column(_models, T("Findings", "Замечания"), "Findings");
        var parameters = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 120 };
        var configurationDetails = new Expander { Header = T("Saved configuration", "Сохранённая конфигурация"), Content = parameters };
        DockPanel.SetDock(configurationDetails, Dock.Bottom); stats.Children.Add(configurationDetails);
        Column(_tools, T("Tool", "Инструмент"), "Tool"); Column(_tools, T("Calls", "Вызовы"), "Calls"); Column(_tools, T("Errors", "Ошибки"), "Errors");
        Column(_tools, T("Timeouts", "Таймауты"), "Timeouts"); Column(_tools, T("Retries", "Повторы"), "Retries"); Column(_tools, T("Total ms", "Всего мс"), "DurationMs"); Column(_tools, T("Output chars", "Символов ответа"), "OutputCharacters");
        _models.SelectionChanged += (_, _) =>
        {
            var selected = _models.SelectedItem as ModelPerformance;
            _tools.ItemsSource = selected?.Tools;
            parameters.Text = selected is null ? "" : selected.Provider + "\n" + selected.Configuration + "\n" + selected.Parameters;
        };
        var tables = new System.Windows.Controls.Grid(); tables.RowDefinitions.Add(new()); tables.RowDefinitions.Add(new());
        tables.Children.Add(_models); System.Windows.Controls.Grid.SetRow(_tools, 1); tables.Children.Add(_tools); stats.Children.Add(tables);
        tabs.Items.Add(new TabItem { Header = T("Model performance", "Статистика моделей"), Content = stats });
        Loaded += async (_, _) => await Guard(async () => {
            await LoadRuns();
            var all = await Task.Run(() => _store.Performance(_project));
            var options = new[] { new ModelOption(null, T("All models", "Все модели")) }.Concat(all.Select(m => new ModelOption(m.Configuration, m.Model + " · " + m.Configuration[..8]))).ToArray();
            _modelA.ItemsSource = options; _modelB.ItemsSource = options; _modelA.SelectedIndex = _modelB.SelectedIndex = 0;
            await LoadStats();
        });
    }
    private async Task LoadRuns()
    {
        var runs = await Task.Run(() => _store.Runs(_project, _before));
        _runs.ItemsSource = runs; _runs.SelectedIndex = runs.Count > 0 ? 0 : -1;
        _status.Text = runs.Count == 0 ? T("No runs yet.", "Запусков пока нет.") : T("Full logs: last 100 completed runs plus active runs.", "Полные логи: последние 100 завершённых запусков плюс активные.");
    }
    private async Task LoadStats()
    {
        var from = _from.SelectedDate?.ToUniversalTime().ToString("O");
        var to = _to.SelectedDate?.AddDays(1).ToUniversalTime().ToString("O");
        var paired = _paired.IsChecked == true; var a = _modelA.SelectedValue as string; var b = _modelB.SelectedValue as string;
        var stats = await Task.Run(() => _store.Performance(_project, from, to, paired, a, b));
        _models.ItemsSource = stats; _models.SelectedIndex = stats.Count > 0 ? 0 : -1;
        _status.Text = stats.Count == 0 ? T("No matching model runs.", "Нет запусков моделей для выбранного сравнения.") : T("Statistics survive log cleanup. Finding count does not measure review quality.", "Статистика сохраняется после очистки логов. Число замечаний не измеряет качество ревью.");
    }
}
