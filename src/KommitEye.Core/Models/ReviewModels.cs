namespace KommitEye.Models;

public sealed record CommitInfo(
    string Sha,
    string Author,
    DateTimeOffset Date,
    string Subject,
    string AuthorEmail = "",
    string Message = "",
    CommitSize? Size = null);

public sealed record CommitSize(int Files, long AddedLines, long DeletedLines, int BinaryFiles);

public sealed record BranchHead(string BranchRef, string Sha);

public sealed record CommitChoice(string Sha, string Subject, string Author = "", DateTimeOffset? Date = null, string Message = "")
{
    public string Display => $"{Sha[..8]} — {Subject}";
}

public sealed record Finding(
    string File,
    int? Line,
    string Side,
    string Description);

public sealed record GitRepositoryIdentity(
    string WorkTreeRoot,
    string GitDirectory,
    string CommonGitDirectory)
{
    public bool IsLinkedWorktree => !GitDirectory.Equals(
        CommonGitDirectory,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

public sealed class ReviewResult
{
    public bool BudgetSkipped { get; set; }
    public string? Failure { get; set; }
    public TimeSpan? AnalysisDuration { get; set; }
    public string ReportMarkdown { get; set; } = "";
    public string RepositoryIdentity { get; set; } = "";
    public string AuthorEmail { get; set; } = "";
    public List<Finding> Findings { get; } = [];
    public List<string> SkippedData { get; } = [];
    public List<Finding> NeedsVerification { get; } = [];
    public string? UnstructuredResponse { get; set; }
    public bool EmptyDiff { get; set; }
    public bool AllFilesExcluded { get; set; }
    public List<string> ExcludedFiles { get; } = [];
}

public sealed class RepositoryState
{
    public const int CurrentSchemaVersion = 3;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public Dictionary<string, RepositoryReviewState> Repositories { get; set; } =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
}

public sealed class RepositoryReviewState
{
    public Dictionary<string, int> ConsecutiveBudgetSkips { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> LastReviewedCommits { get; set; } =
        new(StringComparer.Ordinal);
    public Dictionary<string, string> PendingStartCommits { get; set; } =
        new(StringComparer.Ordinal);
}

public enum ReviewStage { Started, PreparingDiff, Request, Waiting, Response, Parsing, Report, SavingCursor, Completed, Failed, Canceled, Tool, ToolRejected, FormatCorrection, AgentStarted, ScheduledPause, ModelUnavailable, CheckingRepository, WaitingForChanges }

public sealed record ReviewProgress(ReviewStage Stage, string Model, string Commit, string Detail = "");

public sealed record CommitReviewed(string RepositoryPath, string BranchRef, string Sha,
    int FindingCount, bool HasUnstructuredResponse, bool EmptyDiff, bool Manual,
    string ReportMarkdown = "", string RepositoryIdentity = "", string AuthorEmail = "", bool Failed = false, bool BudgetSkipped = false,
    int NeedsVerificationCount = 0, bool AllFilesExcluded = false);
