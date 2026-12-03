using System.Text;
using KommitEye.Models;
using KommitEye.Services;

static class ReviewLogDownloadChecks
{
    static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }

    public static async Task Run(string root)
    {
        var store = new ReportStore(root);
        var model = new ModelProfile { Model = "fixture", Endpoint = "https://example.invalid/v1" };
        var sha = new string('a', 40);
        var commit = new CommitInfo(sha, "Fixture", DateTimeOffset.UtcNow, "Repeated review");
        long firstRun;
        using (var trace = new ReviewTrace(store, "project", root, "main", sha, model, _ => { }))
        {
            firstRun = trace.RunId;
            for (var i = 0; i < 620; i++) trace.Log("model", $"old-run-event-{i:D3} " + new string('x', 500));
            store.Save("fixture.md", "fixture.md", root, "main", commit, new(), true, "first report", default);
            trace.Finish("completed", new());
        }
        var firstReport = store.Browse().Items.Single();
        long secondRun;
        using (var trace = new ReviewTrace(store, "project", root, "main", sha, model, _ => { }))
        {
            secondRun = trace.RunId;
            trace.Log("model", "new-run-only-event");
            store.Save("fixture.md", "fixture.md", root, "main", commit, new(), true, "second report", default);
            trace.Finish("completed", new());
        }
        var secondReport = store.Browse().Items.Single();
        var runLog = store.RunLogText(firstRun);
        Check(runLog.Contains("old-run-event-000") && runLog.Contains("old-run-event-619") &&
            !runLog.Contains("new-run-only-event") && store.RunLogText(secondRun).Contains("new-run-only-event"),
            "diagnostic run download includes every page and stays scoped to the selected attempt");
        var versions = store.Browse(includeArchived: true).Items;
        Check(versions.Count == 2 && versions.All(r => r.FullLogAvailable) &&
            versions.Single(r => r.Id == firstReport.Id).Archived, "current and archived reports expose their own retained log availability");

        Check(versions.All(v => store.GetRepeatTarget(v.Id) is { } target && target.Project == "project" &&
            target.Sha == sha && target.Branch == "main" && target.Repository == v.Repository),
            "archived and current reruns use the immutable report target");

        async Task<(bool Found, string Text)> Export(long reportId)
        {
            using var output = new MemoryStream();
            var found = await store.TryWriteReviewLogAsync(output, reportId);
            return (found, Encoding.UTF8.GetString(output.ToArray()));
        }
        var oldLog = await Export(firstReport.Id);
        var newLog = await Export(secondReport.Id);
        Check(oldLog.Found && oldLog.Text.Length > 300000 && oldLog.Text.Contains("old-run-event-000") &&
            oldLog.Text.Contains("old-run-event-619") && !oldLog.Text.Contains("new-run-only-event") &&
            oldLog.Text.Contains($"===== run={firstRun} =====") && !oldLog.Text.Contains($"===== run={secondRun} ====="),
            "archived report downloads its full original run beyond paging and tail limits");
        Check(newLog.Found && newLog.Text.Contains("new-run-only-event") && !newLog.Text.Contains("old-run-event"),
            "re-review download cannot mix logs from another run of the same commit");
        Check(await Export(long.MaxValue) == (false, ""), "unknown report has no log download or partial header");

        store.Save("fixture.md", "fixture.md", root, "main", commit with { Sha = new string('b', 40) },
            new(), true, "report without a recorded run", default);
        var noLog = store.Browse().Items.Single(r => r.Sha != sha);
        Check(!noLog.FullLogAvailable && await Export(noLog.Id) == (false, ""), "reports without a recorded log are unavailable");

        var modelKey = store.RegisterModel(model);
        for (var i = 0; i < 99; i++)
        {
            var run = store.StartRun("project", root, "main", i.ToString("x40"), modelKey);
            store.FinishRun(run, "completed", 0, 0, null);
        }
        versions = store.Browse(includeArchived: true).Items;
        Check(!versions.Single(r => r.Id == firstReport.Id).FullLogAvailable &&
            versions.Single(r => r.Id == secondReport.Id).FullLogAvailable && await Export(firstReport.Id) == (false, ""),
            "retention disables the expired archive while the newer report log remains downloadable");
        store.ClearRunDetails("project");
        Check(!store.Browse().Items.Single(r => r.Id == secondReport.Id).FullLogAvailable &&
            await Export(secondReport.Id) == (false, ""), "manual cleanup disables downloads immediately without deleting reports");
    }
}
