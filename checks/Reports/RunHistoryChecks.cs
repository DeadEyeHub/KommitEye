using KommitEye.Models;
using KommitEye.Services;
using Microsoft.Data.Sqlite;

static class RunHistoryChecks
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }
    public static async Task Run(string root)
    {
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "reports.db");
        object? Sql(string sql)
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()); db.Open();
            using var command = db.CreateCommand(); command.CommandText = sql; return command.ExecuteScalar();
        }
        Sql("""
            CREATE TABLE report_groups(id INTEGER PRIMARY KEY,name TEXT NOT NULL,repository_key TEXT,branch TEXT,header TEXT NOT NULL,modified TEXT NOT NULL,archived INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE reviews(id INTEGER PRIMARY KEY,group_id INTEGER NOT NULL REFERENCES report_groups(id),commit_sha TEXT NOT NULL,
                author TEXT,author_email TEXT,commit_date TEXT,subject TEXT,reviewed_at TEXT,manual INTEGER,failure TEXT,empty_diff INTEGER,
                duration_ticks INTEGER,unstructured_response TEXT,markdown TEXT NOT NULL,UNIQUE(group_id,commit_sha));
            CREATE TABLE findings(review_id INTEGER NOT NULL REFERENCES reviews(id) ON DELETE CASCADE,ordinal INTEGER NOT NULL,
                file TEXT NOT NULL,line INTEGER,side TEXT NOT NULL,description TEXT NOT NULL,PRIMARY KEY(review_id,ordinal));
            CREATE TABLE author_feedback(review_id INTEGER NOT NULL,ordinal INTEGER NOT NULL,email TEXT NOT NULL,status TEXT NOT NULL,
                comment TEXT NOT NULL,responded_at TEXT NOT NULL,PRIMARY KEY(review_id,ordinal),FOREIGN KEY(review_id,ordinal) REFERENCES findings(review_id,ordinal));
            INSERT INTO report_groups VALUES(7,'legacy.md',NULL,'main','# report','2026-01-01T00:00:00Z',0);
            INSERT INTO reviews(id,group_id,commit_sha,author_email,reviewed_at,markdown) VALUES(23,7,'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa','author@test.invalid','2026-01-01T00:00:00Z','original review');
            INSERT INTO findings VALUES(23,0,'old.cs',1,'NEW','original finding');
            INSERT INTO author_feedback VALUES(23,0,'author@test.invalid','confirmed','keep this response','2026-01-01T00:00:00Z');
            PRAGMA user_version=3;
            """);
        var store = new ReportStore(root);
        Check(store.ReadReview(23) == "original review" && store.AuthorDetail(23, null)!.Findings[0].Comment == "keep this response", "v3 migration preserves review IDs, findings and author responses");
        Check(store.Runs(null).Single().Legacy && store.Browse().Items.Single().RunId == 23, "migrated review gets a run ID and unknown model");
        Check(File.Exists(Path.Combine(root, "reports.pre-4.2.0.db")) && Sql("PRAGMA foreign_key_check") is null, "migration backs up SQLite and preserves foreign keys");
        var model = new ModelProfile { Model = "model-a", Name = "Original profile", Endpoint = "https://example.test/v1?api_key=hidden", ApiKey = "fixture-secret" };
        var keyA = store.RegisterModel(model);
        var renamed = model.Clone(); renamed.Name = "Renamed"; renamed.ApiKey = "another-secret";
        Check(store.RegisterModel(renamed) == keyA, "renaming a profile or rotating a credential does not split model statistics");
        var modelB = model.Clone(); modelB.Model = "model-b"; var keyB = store.RegisterModel(modelB);
        var changed = model.Clone(); changed.Parameters.Temperature = .2;
        Check(store.RegisterModel(changed) != keyA, "model parameter changes create a distinct immutable configuration");
        var sha = new string('a', 40); var commit = new CommitInfo(sha, "Author", DateTimeOffset.UtcNow, "Subject", "author@test.invalid");
        long first; var journal = new List<string>();
        using (var trace = new ReviewTrace(store, "project", root, "main", sha, model, message => { journal.Add(message); ReviewTrace.Current?.Log("journal", message); }))
        {
            first = trace.RunId;
            trace.Log("model", "Bearer fixture-secret password=hidden");
            trace.Log("model", """
                MODEL response | response_id=local | request_id=batch | model=fixture | status=completed
                started: now; finish_reason: tool_calls

                content:
                Inspect the changed path.

                tool_calls:
                {"id":"provider-1","function":{"name":"git_diff","arguments":"{}"}}
                {"id":"provider-2","function":{"name":"git_diff","arguments":"{}"}}
                """);
            trace.Log("model", """Review round 1/100; empty recovery attempts=0; {"request_id":"batch","usage":{"prompt_tokens":10,"completion_tokens":20,"total_tokens":30}}""");
            try { await ReviewTrace.InvokeToolAsync("git_diff", "{}", "provider-1", _ => throw new TimeoutException("timeout")); } catch (TimeoutException) { }
            await ReviewTrace.InvokeToolAsync("git_diff", "{}", "provider-2", _ => Task.FromResult("{\"status\":\"ok\"}"));
            trace.Usage(new TokenUsage(10, 20, 30)); trace.Usage(null);
            store.Save("legacy.md", "legacy.md", root, "main", commit, new ReviewResult(), false, "new review", default);
            trace.Finish("completed", new ReviewResult());
        }
        Check(store.Browse().Items.Single().RunId == first && store.ReadReview(23) == "original review", "repeat review archives its predecessor without breaking its URL");
        var stats = store.StatisticsForRun(first)!;
        var calls = store.DiagnosticCalls(first, 0, "git_diff");
        var reply = store.InspectCall(calls[0].CallId)!.Response!;
        Check(reply.DurationMs == null && reply.FirstDataMs == null, "historical replies without measured timing remain unknown");
        var human = store.HumanJournal("project", null)!;
        Check(human.Select(e => e.Kind).SequenceEqual(new[] { "journal", "model", "tool", "tool", "journal" }) &&
            human[1].Message.Contains("Inspect the changed path.") && human[2].Status == "timeout" &&
            human[3].Message == "git_diff" && human[3].CallId == calls[1].CallId &&
            store.HumanJournal("project", human[^1].Id) == null && store.HumanJournal("other-project", null)!.Count == 0,
            "human journal keeps ordered model replies, tool outcomes and review boundaries, and skips unchanged payloads");
        Check(stats.Tokens == 30 && stats.Requests == 2 && stats.MissingUsage == 1 && stats.Tools.Single().Calls == 2,
            "per-run statistics keep partial usage separate from tool execution");
        Check(calls.Select(c => c.Number).SequenceEqual(new long[]{1,2}) && reply.ToolCount == 2 && reply.Usage?.Total == 30 &&
            store.InspectCall(calls[1].CallId)!.Response?.Id == reply.Id && reply.Body.Contains("Inspect the changed path."),
            "both calls resolve to their shared historical model response and measured request tokens");
        Check(store.DiagnosticResponses(first,0).Single().Id == reply.Id && store.ReadResponse(first+1,reply.Id) == null &&
            store.Runs(null, search:"Subject").Any(r => r.Id == first), "response isolation and commit search");
        Check(store.Browse(includeArchived: true).Items.Single(r => r.Id == 23).Archived && store.AuthorDetail(23, null)!.Findings[0].Comment == "keep this response", "archived findings retain author responses");
        Check(journal.Any(s => s.Contains($"call_id={first}_001")), "tool errors include the same local call ID in the journal");
        Check(journal.All(s => !s.Contains("Ревью начато") && !s.Contains("Ошибка инструмента")), "new trace messages use English without Russian duplicates");
        Check(store.ToolCall($"{first}_002") is { Status: "completed", ProviderCallId: "provider-2" } retry && retry.RetryOf == $"{first}_001", "retry gets a new ID and a reference to the failed call");
        Check(!store.RunLogText(first).Contains("fixture-secret") && !store.RunLogText(first).Contains("password=hidden"), "persisted logs redact credentials");
        var a = store.Performance("project").Single();
        Check(a.TotalTokens == 30 && a.MissingUsage == 1 && a.Tools.Single() is { Calls: 2, Errors: 1, Timeouts: 1, Retries: 1 }, "model statistics include tokens, missing usage, failures, timeouts and retries");
        var second = store.StartRun("project", root, "main", sha, keyB); store.RecordRunUsage(second, keyB, new(5, 5, 10)); store.FinishRun(second, "completed", 1000, 0, null);
        var third = store.StartRun("project", root, "main", new string('b', 40), keyB); store.FinishRun(third, "completed", 9000, 0, null);
        Check(store.Performance("project", paired: true, modelA: keyA, modelB: keyB).All(m => m.Runs == 1), "paired model comparison excludes unmatched commits");
        Check(store.Performance("project", from: "2099-01-01").Count == 0, "date filters apply to model and tool statistics");
        var latest = store.StartRun("project", root, "main", sha, keyB); store.FinishRun(latest, "completed", 2000, 0, null);
        Check(store.Performance("project", paired: true, modelA: keyA, modelB: keyB).Single(m => m.Configuration == keyB).MedianMs == 2000, "paired comparison uses the latest attempt per configuration");
        var active = store.StartRun("project", root, "main", "active", keyA);
        var ids = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => new ReportStore(root).StartTool(active, keyA, "git_file", "{}", null).Id)));
        Check(ids.Distinct().Count() == 20 && new ReportStore(root).StartTool(active, keyA, "git_file", "{}", null).Id == $"{active}_021", "parallel calls and recreated stores allocate unique persistent call IDs");
        store.AppendRunLog(active, "model", "active log");
        for (var i = 0; i < 101; i++)
        {
            var run = store.StartRun("project", root, "main", i.ToString("x40"), keyA);
            store.AppendRunLog(run, "model", "full log"); store.FinishRun(run, "completed", 100, 0, null);
        }
        Check(store.ToolCall($"{first}_001") is null && store.RunLogText(first) == "", "retention deletes old detailed calls and logs");
        Check(store.Runs("project", limit: 1000).Count(r => r.DetailsRetained && r.Status != "running") == 100 && store.RunLogText(active).Contains("active log"), "retention keeps 100 terminal runs plus active runs per project");
        var matches = store.Runs(null, status: "completed", limit: 1000, search: "main");
        var runPage = store.DiagnosticRunPage("main", "completed", 3);
        Check(runPage.Page == 3 && runPage.TotalPages == (matches.Count + 24) / 25 &&
            runPage.Items.SequenceEqual(matches.Skip(50).Take(25)), "numbered run pages use the same search and status filters");
        Check(store.Performance("project").Single(m => m.Configuration == keyA).TotalTokens == 30 && store.ReadReview(23) == "original review", "retention preserves statistics, reports and run metadata");
        for (var i = 0; i < 620; i++) store.AppendRunLog(active, "model", $"full-event-{i:D3}: " + new string('x', 1000));
        store.AppendRunLog(active, "journal", $"Review started / Ревью начато | run={active}");
        store.AppendRunLog(active, "journal", $"Tool error / Ошибка инструмента git_diff | call_id={active}_001 | failed: пример ошибки");
        store.AppendRunLog(active, "model", "Исходный ответ модели сохраняется");
        var other = store.StartRun("other-project", root, "main", "other", keyA);
        store.AppendRunLog(other, "model", "other-project-event");
        async Task<string> Export(string? project)
        {
            using var output = new MemoryStream(); await store.WriteRetainedLogAsync(output, project);
            return System.Text.Encoding.UTF8.GetString(output.ToArray());
        }
        var full = await Export("project");
        Check(full.Length > 620000 && full.Contains("full-event-000") && full.Contains("full-event-619") &&
            System.Text.RegularExpressions.Regex.Matches(full, "===== run=").Count == 101 && !full.Contains($"===== run={first} ====="),
            "full log exports 100 retained finished runs plus active runs without tail limits");
        Check(!full.Contains("Ревью начато") && !full.Contains("Ошибка инструмента") && full.Contains("пример ошибки") && full.Contains("Исходный ответ модели"),
            "export cleans old bilingual service labels and preserves original diagnostic content");
        Check(!full.Contains("other-project-event") && (await Export(null)).Contains("other-project-event"), "full export supports all projects or one project");
        Check((await Export("missing")).Contains("No retained runs."), "empty full log download is explicit");
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel(); using var output = new MemoryStream();
            try { await store.WriteRetainedLogAsync(output, token: canceled.Token); throw new Exception("Export ignored cancellation"); }
            catch (OperationCanceledException) { }
        }
        Check(JournalText.ForDisplay("2026-12-01 01:02:03 | Review started / Ревью начато | run=42") ==
            "2026-12-01 01:02:03 | Review started | run=42", "existing journal tail removes legacy Russian duplicate");
        store.ClearRunDetails("project");
        Check(store.RunLogText(active).Contains("active log") && store.Performance("project").Count == 2, "manual cleanup preserves active runs and model statistics");
        var recent = store.StartRun("project", root, "main", "recent", keyA);
        var unfinished = store.StartTool(recent, keyA, "git_diff", "{}", null).Id;
        for (int i = 0; i < 51; i++) store.StartTool(recent, keyA, "git_file", "{}", null);
        var lastCalls = store.DiagnosticCallPage(recent, "git_file", int.MaxValue);
        Check(lastCalls is { Page: 2, TotalPages: 2 } && lastCalls.Items.Single().Number == 52 &&
            store.DiagnosticCallPage(recent, "unknown", 1).TotalPages == 0, "call pages honor tool filters and clamp stale page numbers");
        Sql($"""
            WITH RECURSIVE seq(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM seq WHERE n<101)
            INSERT INTO run_logs(run_id,time,kind,message)
            SELECT {recent},'2026-01-01T10:00:02.2500000+00:00','model',
                'MODEL response | status=completed' || char(10) || 'started: 2026-01-01T10:00:01.0000000+00:00; finish_reason: stop' FROM seq
            """);
        var lastReplies = store.DiagnosticResponsePage(recent, 3);
        var historical = lastReplies.Items.Single();
        Check(lastReplies.TotalPages == 3 && historical is { EstimatedReadMs: 1250, DurationMs: null } &&
            store.ReadResponse(recent, historical.Id)?.EstimatedReadMs == 1250, "legacy read time and direct last-page navigation agree with the expanded response");
        store.RecoverInterruptedRuns();
        Check(store.Runs("project", limit: 1000).Single(r => r.Id == active).Status == "interrupted" && store.ToolCall(unfinished)!.Status == "interrupted", "host restart marks unfinished runs and calls interrupted");
        Check(Sql("PRAGMA foreign_key_check") is null, "all history and cleanup operations preserve foreign keys");
    }
}
