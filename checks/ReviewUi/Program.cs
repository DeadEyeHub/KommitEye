using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using KommitEye;
using KommitEye.Models;
using KommitEye.Services;
using Localization = KommitEye.Services.Localization;

static class Program
{
    [STAThread]
    static void Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "kommiteye-review-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root); Environment.SetEnvironmentVariable("KOMMITEYE_DATA_DIR", root);
        Console.WriteLine("UI fixture: " + root);
        var store = new ReportStore(root);
        var config = new ConfigurationStore(); config.InitializeProjects();
        var project = config.LoadSettings(); project.DisplayName = "Review history fixture"; project.RepositoryPath = root; project.BranchRef = "main"; project.AutoStart = false; config.SaveSettings(project);
        var profile = new ModelProfile { Name = "Fixture A", Model = "fixture-model-a", Endpoint = "https://fixture.invalid/v1" };
        config.SaveModels(new ModelsConfiguration { ActiveProfile = profile.Name, Profiles = { profile } });
        for (var i = 0; i < 4; i++)
        {
            var current = profile.Clone(); current.Model = i % 2 == 0 ? "fixture-model-a" : "fixture-model-b";
            using var trace = new ReviewTrace(store, project.ProjectId, root, "main", new string('a', 40), current, message => ReviewTrace.Current?.Log("journal", message));
            try { ReviewTrace.InvokeToolAsync("git_diff", "{}", "fixture-provider-id", _ => throw new TimeoutException("Fixture timeout")).GetAwaiter().GetResult(); } catch (TimeoutException) { }
            ReviewTrace.InvokeToolAsync("git_diff", "{}", "fixture-retry", _ => Task.FromResult("{\"status\":\"ok\"}")).GetAwaiter().GetResult();
            for (var n = 0; n < 100; n++) trace.Log("model", $"Fixture log line {n}: review progress for {current.Model}");
            trace.Usage(new TokenUsage(1000 + i * 10, 500, 1500 + i * 10));
            var commit = new CommitInfo(new string('a', 40), "Fixture author", DateTimeOffset.UtcNow,
                "Полное название коммита: автоматический поиск по последним 500 изменениям, сохранение описания и размера в отчётах",
                Message: "Полное описание коммита\n\nНесколько строк с подробностями.\n```\n<script>inert</script>", Size: new CommitSize(12, 123, 45, 2));
            store.Save("fixture.md", "fixture.md", root, "main", commit, new ReviewResult(), false,
                ReportRenderer.Render("main", commit, new ReviewResult(), false), default);
            trace.Finish("completed", new ReviewResult());
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/KommitEye;component/Theme.xaml") });
        async void CheckUi()
        {
            try
            {
                Localization.SetLanguage("ru");
                var history = new RunHistoryWindow(store, project.ProjectId) { Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
                history.Show(); await Task.Delay(500);
                Render(history, Path.Combine(root, "history-desktop.png"));
                Descendants<TabControl>(history).Single().SelectedIndex = 1; await Task.Delay(100);
                Render(history, Path.Combine(root, "statistics-desktop.png")); history.Close();
                var reports = new ReportsWindow(new ReportWriter(store)) { Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
                reports.Show(); await Task.Delay(250);
                Descendants<CheckBox>(reports).Single(c => c.Name == "ArchivesBox").IsChecked = true; await Task.Delay(350);
                var entries = Descendants<DataGrid>(reports).Single(); entries.SelectedIndex = 0; await Task.Delay(200);
                if (entries.SelectedItem is not ReviewReportEntry { Size.Files: 12 }) throw new Exception("Commit size missing from report browser.");
                Render(reports, Path.Combine(root, "reports-desktop.png")); reports.Close();
                var log = new LogWindow { Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
                log.SetText(string.Join('\n', Enumerable.Range(1, 200).Select(i => "Fixture line " + i)));
                log.Show(); await Task.Delay(100);
                var box = Descendants<TextBox>(log).Single();
                if (box.VerticalOffset + box.ViewportHeight < box.ExtentHeight - 2) throw new Exception("Log did not open at the bottom.");
                box.ScrollToHome(); await Task.Delay(50); var offset = box.VerticalOffset;
                log.SetText(box.Text + "\nNew fixture line");
                if (box.VerticalOffset != offset) throw new Exception("New log text moved a reader away from the top.");
                log.Close();
                Console.WriteLine("PASS: log opens at bottom and preserves manual scroll position");
                Console.WriteLine("Fixture data and screenshots: " + root);
                Console.WriteLine("Project: " + project.ProjectId);
            }
            catch (Exception e) { Console.Error.WriteLine(e); Environment.ExitCode = 1; }
            finally { app.Shutdown(); }
        }
        app.Dispatcher.BeginInvoke(CheckUi, DispatcherPriority.ApplicationIdle); app.Run();
    }
    static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    static void Render(Window window, string path)
    {
        window.UpdateLayout();
        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32); image.Render(window);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image)); using var file = File.Create(path); png.Save(file);
    }
}
