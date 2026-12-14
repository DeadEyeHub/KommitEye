using System.ComponentModel.DataAnnotations;

namespace KommitEye.Models;

public enum GenerationStage { Review, Packet, CrossFile, Audit, Repair, Skip, Connection }

public sealed record GenerationOptions
{
    public string? Effort { get; set; }
    public bool? PreserveThinking { get; set; }
    [Range(1, int.MaxValue)] public int? TopK { get; set; }
    [Range(0d, 1d)] public double? MinP { get; set; }
    [Range(-2d, 2d)] public double? PresencePenalty { get; set; }
    [Range(-2d, 2d)] public double? FrequencyPenalty { get; set; }
    public double? RepetitionPenalty { get; set; }
    [Range(0, 86400)] public int ThinkingSeconds { get; set; }
    [Range(0, 32000000)] public int ThinkingCharacters { get; set; }
    public bool RetryLower { get; set; } = true;

    public string? Review { get; set; }
    public string? Packet { get; set; }
    public string? CrossFile { get; set; }
    public string? Audit { get; set; }
    public string? Repair { get; set; }
    public string? Skip { get; set; }
    public string? Connection { get; set; }

    public string? OverrideFor(GenerationStage stage) => stage switch
    {
        GenerationStage.Review => Review,
        GenerationStage.Packet => Packet,
        GenerationStage.CrossFile => CrossFile,
        GenerationStage.Audit => Audit,
        GenerationStage.Repair => Repair,
        GenerationStage.Skip => Skip,
        GenerationStage.Connection => Connection,
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };

    public static GenerationOptions RecommendedStages => new()
    {
        Review = "high", Packet = "low", CrossFile = "high", Audit = "low",
        Repair = "off", Skip = "low", Connection = "off"
    };

    public void Validate()
    {
        Validator.ValidateObject(this, new ValidationContext(this), true);
        foreach (var value in Enum.GetValues<GenerationStage>().Select(OverrideFor).Append(Effort))
            if (value is not (null or "off" or "low" or "high" or "xhigh"))
                throw new ValidationException("Invalid reasoning_effort. Use off, low, high or xhigh.");
        if (RepetitionPenalty is <= 0 || new[] { MinP, PresencePenalty, FrequencyPenalty, RepetitionPenalty }
            .Any(value => value.HasValue && !double.IsFinite(value.Value)))
            throw new ValidationException("Sampling values must be finite and repetition_penalty must be positive.");
    }
}

public sealed record GenerationPreset(string Effort, double Temperature, double TopP, int TopK,
    double MinP, double PresencePenalty, double RepetitionPenalty)
{
    public static IReadOnlyList<GenerationPreset> All { get; } =
    [
        new("off", 0.7, 0.8, 20, 0, 1.5, 1),
        new("low", 1, 0.95, 20, 0, 0, 1),
        new("high", 1, 0.95, 20, 0, 0, 1),
        new("xhigh", 1, 0.95, 20, 0, 0, 1)
    ];
}
