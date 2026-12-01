using KommitEye.Models;
using KommitEye.Services;

static class CommitDetailsChecks
{
    public static void Run(string directory)
    {
        var store = new ReportStore(directory);
        var subject = "Полное название " + new string('я', 1000);
        var message = subject + "\n\nОписание с табуляцией\tи переносом\n```\n<script>inert</script>\n<!-- commit:ffff -->";
        var commit = new CommitInfo(new string('e', 40), "Author", DateTimeOffset.UtcNow, subject,
            "author@example.invalid", message, new CommitSize(12, 123, 45, 2));
        var result = new ReviewResult();
        var markdown = ReportRenderer.Render("main", commit, result, false);
        store.Save("details.md", "details.md", directory, "main", commit, result, false, markdown, default);
        var entry = new ReportStore(directory).Browse().Items.Single();
        Check(entry.Subject == subject && entry.Message == message && entry.Size == commit.Size, "commit details survive restart");
        Check(markdown.Contains(subject) && markdown.Contains(commit.Sha) && markdown.Contains("+123 / -45") &&
            markdown.Contains("    <script>inert</script>") && markdown.Contains("    ```"), "report contains full title, SHA, size and literal message");
        var oldId = entry.Id;
        var oldMarkdown = store.ReadReview(oldId);
        store.Save("details.md", "details.md", directory, "main", commit with { Size = new CommitSize(0, 0, 0, 0) },
            result, false, "replacement", default);
        var versions = store.Browse(includeArchived: true).Items;
        Check(versions.Single(v => v.Id == oldId) is { Archived: true } archived && archived.Size == commit.Size &&
            store.ReadReview(oldId) == oldMarkdown, "archived report keeps original metadata and text");
        store.Save("details.md", "details.md", directory, "main", commit with { Sha = new string('f', 40), Message = "", Size = null },
            result, false, "no recorded size", default);
        Check(store.Browse(new string('f', 40)).Items.Single().Size is null, "unknown size remains null, distinct from zero");
    }
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
}
