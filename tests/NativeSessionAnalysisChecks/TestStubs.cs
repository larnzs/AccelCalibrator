namespace ValTrainer.Game;

public sealed class SessionAnalysisEvent
{
    public int Index { get; init; }
    public float T { get; init; }
    public string Kind { get; init; } = "";
    public float? A { get; init; }
    public float? B { get; init; }
    public float CurrentSensitivity { get; init; }
}

public struct SessionAnalysisFrame
{
    public float T { get; init; }
    public float? TrialSensitivity { get; init; }
    public int FocusId { get; init; }
    public float FocusYaw { get; init; }
    public float FocusPitch { get; init; }
    public float FocusRadiusDeg { get; init; }
    public float TargetErrorDeg { get; init; }
    public bool OnTarget { get; init; }
}
