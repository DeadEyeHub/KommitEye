using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using KommitEye.Models;
using static KommitEye.Services.Localization;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Control = System.Windows.Controls.Control;

namespace KommitEye;

public partial class MainWindow
{
    private readonly Dictionary<string, TextBox> _generationNumbers = [];
    private readonly Dictionary<GenerationStage, ComboBox> _stageEfforts = [];
    private ComboBox _profileEffort = null!, _preserveThinking = null!;
    private CheckBox _retryLower = null!;
    private static readonly string[] Efforts = ["off", "low", "high", "xhigh"];

    private void RefreshGenerationLanguage()
    {
        if (_profileEffort == null) return;
        var numbers = _generationNumbers.ToDictionary(pair => pair.Key, pair => pair.Value.Text);
        var stages = _stageEfforts.ToDictionary(pair => pair.Key, pair => pair.Value.SelectedIndex);
        var effort = _profileEffort.SelectedIndex;
        var preserve = _preserveThinking.SelectedIndex;
        var retry = _retryLower.IsChecked;
        BuildGenerationPanel();
        foreach (var (key, value) in numbers) _generationNumbers[key].Text = value;
        foreach (var (key, value) in stages) _stageEfforts[key].SelectedIndex = value;
        _profileEffort.SelectedIndex = effort;
        _preserveThinking.SelectedIndex = preserve;
        _retryLower.IsChecked = retry;
    }

    private void BuildGenerationPanel()
    {
        GenerationPanel.Children.Clear();
        _generationNumbers.Clear();
        _stageEfforts.Clear();
        void Row(StackPanel panel, string label, Control control, string? help = null)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            control.Width = 210;
            control.ToolTip = help;
            AutomationProperties.SetName(control, label);
            DockPanel.SetDock(control, Dock.Right);
            row.Children.Add(control);
            row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, ToolTip = help,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            panel.Children.Add(row);
        }
        StackPanel Section(string title)
        {
            var fields = new StackPanel { Margin = new Thickness(8, 4, 0, 4) };
            GenerationPanel.Children.Add(new Expander { Header = title, Content = fields, Margin = new Thickness(0, 6, 0, 0) });
            return fields;
        }
        void Number(StackPanel panel, string key, string label, string help)
        {
            var box = new TextBox();
            _generationNumbers[key] = box;
            Row(panel, label, box, help);
        }
        void AddButton(WrapPanel panel, string caption, Action click)
        {
            var button = new Button { Content = caption, Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 4, 6, 4) };
            button.Click += (_, _) => click();
            panel.Children.Add(button);
        }

        GenerationPanel.Children.Add(new TextBlock { Text = Text("Response generation · Qwen 4", "Генерация ответа · Qwen 4"),
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 4) });
        var presets = new WrapPanel();
        GenerationPanel.Children.Add(presets);
        string[] names = [Text("Fast", "Быстрый"), Text("Balanced", "Сбалансированный"),
            Text("Deep", "Глубокий"), Text("Maximum", "Максимальный")];
        foreach (var preset in GenerationPreset.All)
            AddButton(presets, names[Array.IndexOf(Efforts, preset.Effort)] + " · " + preset.Effort, () =>
            {
                _profileEffort.SelectedItem = preset.Effort;
                SetNumber("Temperature", preset.Temperature);
                SetNumber("TopP", preset.TopP);
                SetNumber("TopK", preset.TopK);
                SetNumber("MinP", preset.MinP);
                SetNumber("PresencePenalty", preset.PresencePenalty);
                SetNumber("RepetitionPenalty", preset.RepetitionPenalty);
            });
        var auto = Text("Auto (server)", "Авто (сервер)");
        _profileEffort = new ComboBox { ItemsSource = new string[] { auto }.Concat(Efforts).Append(Text("Off (legacy)", "Выкл. (старые модели)")).ToArray() };
        Row(GenerationPanel, Text("Reasoning effort", "Глубина размышлений"), _profileEffort,
            Text("Stage overrides take priority. Legacy off sends enable_thinking=false.",
                "Настройки этапов имеют приоритет. Для старых моделей используется enable_thinking=false."));
        _preserveThinking = new ComboBox { ItemsSource = new[] { auto, Text("Yes", "Да"), Text("No", "Нет") } };
        Row(GenerationPanel, Text("Preserve reasoning in context", "Сохранять размышления в контексте"), _preserveThinking);
        var stages = Section(Text("Reasoning by stage", "Глубина по этапам"));
        foreach (var stage in Enum.GetValues<GenerationStage>())
        {
            var label = stage switch
            {
                GenerationStage.Review => Text("Main review", "Основное ревью"),
                GenerationStage.Packet => Text("Packet review", "Проверка пакета"),
                GenerationStage.CrossFile => Text("Cross-file review", "Проверка связей между файлами"),
                GenerationStage.Audit => Text("Finding audit", "Аудит находок"),
                GenerationStage.Repair => Text("Format repair", "Исправление формата"),
                GenerationStage.Skip => Text("Skip decision", "Решение о пропуске"),
                _ => Text("Connection test", "Проверка подключения")
            };
            var box = new ComboBox { ItemsSource = new[] { Text("Use profile", "Как в профиле") }.Concat(Efforts).ToArray() };
            _stageEfforts[stage] = box;
            Row(stages, label, box);
        }
        var buttons = new WrapPanel();
        stages.Children.Add(buttons);
        AddButton(buttons, Text("Use recommended levels", "Применить рекомендованные уровни"), () => SetStages(GenerationOptions.RecommendedStages));
        AddButton(buttons, Text("Use profile for all", "Все как в профиле"), () => SetStages(new()));
        var sampling = Section(Text("Sampling and output length", "Параметры выборки и длина ответа"));
        sampling.Children.Add(new TextBlock { Text = Text("Leave optional fields blank for server defaults.",
            "Оставьте необязательные поля пустыми для настроек сервера."), TextWrapping = TextWrapping.Wrap });
        Number(sampling, "Temperature", Text("Temperature", "Температура") + " [0–2]", Text("Sampling randomness", "Случайность выбора токенов"));
        Number(sampling, "TopP", "Top P [0.01–1]", Text("Cumulative probability", "Суммарная вероятность кандидатов"));
        Number(sampling, "TopK", "Top K [≥ 1]", Text("Number of top candidates", "Число наиболее вероятных кандидатов"));
        Number(sampling, "MinP", "Min P [0–1]", Text("Relative probability threshold", "Порог относительно самого вероятного токена"));
        Number(sampling, "PresencePenalty", "Presence penalty [−2…2]", Text("Penalize seen tokens", "Штраф за уже встречавшиеся токены"));
        Number(sampling, "FrequencyPenalty", "Frequency penalty [−2…2]", Text("Penalize frequent tokens", "Штраф с учётом частоты токена"));
        Number(sampling, "RepetitionPenalty", "Repetition penalty [> 0]", Text("1 disables the repetition penalty", "При 1 штраф за повторения отключён"));
        Number(sampling, "MaxTokens", Text("Max output tokens", "Максимум токенов ответа"), Text("0 uses the server limit", "0 — лимит сервера"));
        var limits = Section(Text("Reasoning limits", "Защита от долгих размышлений"));
        limits.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Text(
            "Until the first text or tool call. The timer starts with streamed reasoning. 0 disables a limit.",
            "До первого текста или вызова. Таймер запускается с первого фрагмента рассуждений в потоке. 0 отключает лимит.") });
        Number(limits, "ThinkingSeconds", Text("Seconds", "Секунды"), "0–86400");
        Number(limits, "ThinkingCharacters", Text("Characters", "Символы"), "0–32000000");
        _retryLower = new CheckBox { Content = Text("Retry once with lower effort", "Повторить один раз с меньшей глубиной") };
        limits.Children.Add(_retryLower);
    }

    private void SetNumber(string key, object? value) =>
        _generationNumbers[key].Text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

    private void SetStages(GenerationOptions options)
    {
        foreach (var (stage, box) in _stageEfforts)
            box.SelectedIndex = Array.IndexOf(Efforts, options.OverrideFor(stage)) + 1;
    }

    private void ShowGeneration(ModelParameters parameters)
    {
        var options = parameters.Generation ?? new();
        _profileEffort.SelectedIndex = parameters.DisableThinking ? Efforts.Length + 1 : Array.IndexOf(Efforts, options.Effort) + 1;
        _preserveThinking.SelectedIndex = options.PreserveThinking switch { true => 1, false => 2, null => 0 };
        SetStages(options);
        _retryLower.IsChecked = options.RetryLower;
        foreach (var key in _generationNumbers.Keys)
        {
            var property = typeof(ModelParameters).GetProperty(key);
            SetNumber(key, property != null ? property.GetValue(parameters) : typeof(GenerationOptions).GetProperty(key)!.GetValue(options));
        }
    }

    private void ReadGeneration(ModelParameters parameters)
    {
        string? Selected(ComboBox box) => box.SelectedIndex is >= 1 and <= 4 ? (string)box.SelectedItem : null;
        parameters.DisableThinking = _profileEffort.SelectedIndex == Efforts.Length + 1;
        var options = new GenerationOptions
        {
            Effort = Selected(_profileEffort),
            PreserveThinking = _preserveThinking.SelectedIndex switch { 1 => true, 2 => false, _ => null },
            RetryLower = _retryLower.IsChecked == true
        };
        foreach (var (stage, box) in _stageEfforts)
            typeof(GenerationOptions).GetProperty(stage.ToString())!.SetValue(options, Selected(box));
        foreach (var (key, box) in _generationNumbers)
        {
            var main = typeof(ModelParameters).GetProperty(key);
            var property = main ?? typeof(GenerationOptions).GetProperty(key)!;
            var type = Nullable.GetUnderlyingType(property.PropertyType);
            var text = box.Text.Trim().Replace(',', '.');
            if (text.Length == 0 && type != null) continue;
            try
            {
                var value = Convert.ChangeType(text, type ?? property.PropertyType, CultureInfo.InvariantCulture);
                property.SetValue(main == null ? options : parameters, value);
            }
            catch (Exception error) when (error is FormatException or OverflowException)
            {
                throw new InvalidOperationException(Text("Invalid value for ", "Недопустимое значение для ") + key);
            }
        }
        parameters.Generation = options == new GenerationOptions() ? null : options;
    }
}
