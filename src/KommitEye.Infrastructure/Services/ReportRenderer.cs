using System.Text;
using KommitEye.Models;

namespace KommitEye.Services;

public static class ReportRenderer
{
    public static string Render(string branch, CommitInfo commit, ReviewResult result, bool manualReview)
    {
        var text = new StringBuilder();

        text.AppendLine($"<!-- commit:{commit.Sha} -->")
            .AppendLine($"## `{commit.Sha[..Math.Min(8, commit.Sha.Length)]}` - {Escape(commit.Subject)}{ManualLabel(manualReview)}")
            .AppendLine()
            .AppendLine($"- SHA: `{commit.Sha}`")
            .AppendLine(Localization.Format("- Branch: {0}", "- Ветка: {0}", Escape(branch)))
            .AppendLine(Localization.Format("- Author: {0}", "- Автор: {0}", Escape(commit.Author)))
            .AppendLine(Localization.Format(
                "- Date: {0:yyyy-MM-dd HH:mm:ss zzz}",
                "- Дата: {0:yyyy-MM-dd HH:mm:ss zzz}",
                commit.Date))
            .AppendLine(Localization.Format("- Result: {0}", "- Результат: {0}", DescribeResult(result)))
            .AppendLine();

        if (commit.Size is { } size)
            text.AppendLine(Localization.Format("- Commit size: {0} files; +{1} / -{2} lines; binary files: {3}",
                "- Размер коммита: файлов — {0}; строк +{1} / -{2}; бинарных файлов — {3}",
                size.Files, size.AddedLines, size.DeletedLines, size.BinaryFiles)).AppendLine();
        else text.AppendLine(Localization.Text("- Commit size: not recorded", "- Размер коммита: не сохранён")).AppendLine();

        if (!string.IsNullOrEmpty(commit.Message) && commit.Message != commit.Subject)
        {
            text.AppendLine(Localization.Text("### Full commit message", "### Полное описание коммита")).AppendLine();
            // Indented code preserves arbitrary commit text, including Markdown fences and HTML.
            foreach (var line in commit.Message.Replace("\r\n", "\n").Split('\n')) text.Append("    ").AppendLine(line);
            text.AppendLine();
        }

        if (result.AnalysisDuration is { } duration)
        {
            var elapsed = FormattableString.Invariant($"{(long)duration.TotalHours:00}:{duration.Minutes:00}:{duration.Seconds:00}.{duration.Milliseconds:000}");
            text.AppendLine(Localization.Format("- Analysis duration: {0}", "- Длительность анализа: {0}", elapsed)).AppendLine();
        }

        if (result.ExcludedFiles.Count > 0)
        {
            text.AppendLine(Localization.Text("### Files excluded by project rules", "### Файлы, исключённые правилами проекта")).AppendLine();
            foreach (var path in result.ExcludedFiles) text.AppendLine($"- `{Escape(path)}`");
            text.AppendLine().AppendLine(Localization.Text("The result applies only to files included in the review.", "Результат относится только к файлам, включённым в проверку.")).AppendLine();
        }

        if (result.SkippedData.Count > 0)
        {
            text.AppendLine(Localization.Text("### Repetitive data skipped", "### Однотипные данные пропущены")).AppendLine();
            text.AppendLine(Localization.Text("Individual values were not reviewed.", "Значения по отдельности не проверялись.")).AppendLine();
            foreach (var block in result.SkippedData) text.AppendLine($"- {Escape(block)}");
            text.AppendLine();
        }

        foreach (var finding in result.Findings)
        {
            var line = finding.Line?.ToString() ?? Localization.Text("line unknown", "строка неизвестна");
            var side = finding.Side.Equals("OLD", StringComparison.OrdinalIgnoreCase)
                ? Localization.Text(", deleted line", ", удаленная строка")
                : finding.Side.Equals("HUNK", StringComparison.OrdinalIgnoreCase)
                    ? Localization.Text(", changed block", ", измененный блок")
                    : string.Empty;
            text.AppendLine($"### `{Escape(finding.File)}:{line}`{side}")
                .AppendLine()
                .AppendLine(Escape(finding.Description))
                .AppendLine();
        }

        if (result.NeedsVerification.Count > 0)
        {
            text.AppendLine(Localization.Text("### Possible", "### Возможно")).AppendLine();
            foreach (var item in result.NeedsVerification)
                text.AppendLine($"- `{Escape(item.File)}:{item.Line} ({Escape(item.Side)})` — {Escape(item.Description)}");
            text.AppendLine();
        }
        if (result.UnstructuredResponse is not null)
        {
            text.AppendLine(Localization.Text(
                    "### Unstructured model response",
                    "### Неструктурированный ответ модели"))
                .AppendLine()
                .AppendLine(Localization.Text(
                    "The response could not be fully parsed and was preserved:",
                    "Ответ не удалось полностью разобрать, поэтому он сохранен целиком:"))
                .AppendLine()
                .AppendLine("```text")
                .AppendLine(result.UnstructuredResponse.Replace("```", "'''"))
                .AppendLine("```")
                .AppendLine();
        }

        return text.ToString();
    }

    private static string DescribeResult(ReviewResult result)
    {
        if (result.BudgetSkipped)
            return Localization.Text("Skipped — review incomplete: ", "Пропущен — проверка не завершена: ") + Escape(result.Failure ?? "");
        if (result.Failure is not null)
            return Localization.Text("review failed; skipped: ", "проверка не выполнена; пропущен: ") + Escape(result.Failure);
        if (result.EmptyDiff)
            return Localization.Text("empty diff; no model request", "пустой diff; запрос к модели не выполнялся");
        if (result.AllFilesExcluded)
            return Localization.Text("all files excluded; no model request", "все файлы исключены; запрос к модели не выполнялся");
        if (result.NeedsVerification.Count > 0 && result.Findings.Count == 0)
            return Localization.Format("Possible ({0})", "Возможно ({0})", result.NeedsVerification.Count);
        if (result.NeedsVerification.Count > 0)
            return Localization.Format("confirmed: {0}, possible: {1}", "подтверждено: {0}, возможно: {1}",
                result.Findings.Count, result.NeedsVerification.Count);
        if (result.Findings.Count > 0)
            return Localization.Format(
                "potential bugs: {0}",
                "потенциальных ошибок: {0}",
                result.Findings.Count);
        return result.UnstructuredResponse is null
            ? Localization.Text("no bugs found", "ошибок не найдено")
            : Localization.Text("unstructured model response", "неструктурированный ответ модели");
    }

    private static string ManualLabel(bool manualReview) => manualReview
        ? Localization.Text(" (manual review)", " (ручная проверка)")
        : string.Empty;

    private static string Escape(string value) => value.Replace("\r", " ").Replace("\n", " ");

}
