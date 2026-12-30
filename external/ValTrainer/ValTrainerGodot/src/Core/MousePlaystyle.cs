namespace ValTrainer.Core;

/// <summary>One global player-defined aiming style, kept separate from the old per-Sens-Finder overrides.</summary>
public static class MousePlaystyle
{
    public const int Hybrid = 0;
    public const int ArmOnly = 1;
    public const int WristOnly = 2;

    public static int Normalize(int value) => Math.Clamp(value, Hybrid, WristOnly);

    public static string Name(int value) => Normalize(value) switch
    {
        ArmOnly => "Arm Only",
        WristOnly => "Wrist Only",
        _ => "Hybrid",
    };

    /// <summary>Legacy Sens Finder enum order is Wrist=0, Hybrid=1, Arm=2.</summary>
    public static int ToSensFinderStyle(int value) => Normalize(value) switch
    {
        ArmOnly => 2,
        WristOnly => 0,
        _ => 1,
    };

    public static int FromSensFinderStyle(int value) => Math.Clamp(value, 0, 2) switch
    {
        2 => ArmOnly,
        0 => WristOnly,
        _ => Hybrid,
    };
}
