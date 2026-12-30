using Godot;
using ValTrainer.Valorant;

namespace ValTrainer.Core;

/// <summary>ValTrainer-owned crosshair profile. It deliberately contains only primitive fields so settings.json
/// serialization never depends on VALORANT profile data, saved codes or the VALORANT installation.</summary>
public sealed class NativeCrosshairSettings
{
    /// <summary>Stable identity so a selected native crosshair survives renames and list reordering.</summary>
    public string Id = Guid.NewGuid().ToString("N");
    public string Name = "ValTrainer";
    public bool ScaleToResolution;
    public float ColorR = 0.10f, ColorG = 1f, ColorB = 0.45f, ColorA = 1f;
    public bool OutlineEnabled = true;
    public float OutlineThickness = 1f, OutlineOpacity = 0.75f;
    public float OutlineR = 0f, OutlineG = 0f, OutlineB = 0f, OutlineA = 1f;
    public bool CenterDotEnabled;
    public float CenterDotSize = 2f, CenterDotOpacity = 1f;
    public NativeCrosshairLineSettings Inner = new()
    {
        Show = true, Thickness = 2f, Length = 4f, LengthVertical = 4f, Gap = 2f, Opacity = 1f,
    };
    public NativeCrosshairLineSettings Outer = new()
    {
        Show = false, Thickness = 2f, Length = 3f, LengthVertical = 3f, Gap = 10f, Opacity = 0.8f,
    };

    static float Unit(float v, float fallback) => float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : fallback;
    static float Range(float v, float fallback, float min, float max) =>
        float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

    /// <summary>Creates the shared renderer model. No Valorant file or profile is read on this path.</summary>
    public CrosshairSettings ToRuntime()
    {
        var style = new CrosshairStyle
        {
            Color = new Color(Unit(ColorR, 0.1f), Unit(ColorG, 1f), Unit(ColorB, 0.45f), Unit(ColorA, 1f)),
            HasOutline = OutlineEnabled,
            OutlineThickness = Range(OutlineThickness, 1f, 0f, 8f),
            OutlineOpacity = Unit(OutlineOpacity, 0.75f),
            OutlineColor = new Color(Unit(OutlineR, 0f), Unit(OutlineG, 0f), Unit(OutlineB, 0f), Unit(OutlineA, 1f)),
            CenterDot = CenterDotEnabled,
            CenterDotSize = Range(CenterDotSize, 2f, 0f, 20f),
            CenterDotOpacity = Unit(CenterDotOpacity, 1f),
            Inner = Inner.ToRuntime(),
            Outer = Outer.ToRuntime(),
        };
        return new CrosshairSettings
        {
            Name = string.IsNullOrWhiteSpace(Name) ? "ValTrainer" : Name.Trim(),
            Primary = style,
            Ads = style.Clone(),
            UsePrimaryForAds = true,
            UseAdvancedOptions = false,
            ScaleToResolution = ScaleToResolution,
            ProfileIndex = -1,
            Extras = new CrosshairCodeExtras(),
        };
    }

    /// <summary>Deep copy for a new, independently editable named profile.</summary>
    public NativeCrosshairSettings Clone(string? name = null)
    {
        return new NativeCrosshairSettings
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = string.IsNullOrWhiteSpace(name) ? (Name + " Copy") : name.Trim(),
            ScaleToResolution = ScaleToResolution,
            ColorR = ColorR, ColorG = ColorG, ColorB = ColorB, ColorA = ColorA,
            OutlineEnabled = OutlineEnabled,
            OutlineThickness = OutlineThickness, OutlineOpacity = OutlineOpacity,
            OutlineR = OutlineR, OutlineG = OutlineG, OutlineB = OutlineB, OutlineA = OutlineA,
            CenterDotEnabled = CenterDotEnabled,
            CenterDotSize = CenterDotSize, CenterDotOpacity = CenterDotOpacity,
            Inner = Inner.Clone(),
            Outer = Outer.Clone(),
        };
    }

    public void Reset()
    {
        string id = Id;
        string name = Name;
        var fresh = new NativeCrosshairSettings();
        Id = id;
        Name = name;
        ScaleToResolution = fresh.ScaleToResolution;
        ColorR = fresh.ColorR; ColorG = fresh.ColorG; ColorB = fresh.ColorB; ColorA = fresh.ColorA;
        OutlineEnabled = fresh.OutlineEnabled;
        OutlineThickness = fresh.OutlineThickness; OutlineOpacity = fresh.OutlineOpacity;
        OutlineR = fresh.OutlineR; OutlineG = fresh.OutlineG; OutlineB = fresh.OutlineB; OutlineA = fresh.OutlineA;
        CenterDotEnabled = fresh.CenterDotEnabled;
        CenterDotSize = fresh.CenterDotSize; CenterDotOpacity = fresh.CenterDotOpacity;
        Inner = fresh.Inner; Outer = fresh.Outer;
    }
}

/// <summary>One independent inner or outer crosshair line group, measured in screen pixels at 1080p.</summary>
public sealed class NativeCrosshairLineSettings
{
    public bool Show = true;
    public float Thickness = 2f;
    public float Length = 4f;
    public float LengthVertical = 4f;
    public float Gap = 2f;
    public float Opacity = 1f;
    public bool SeparateVerticalLength;
    public bool MovementError;
    public float MovementErrorScale = 1f;
    public bool ShootingError;
    public float FiringErrorScale = 1f;

    public NativeCrosshairLineSettings Clone() => new()
    {
        Show = Show,
        Thickness = Thickness,
        Length = Length,
        LengthVertical = LengthVertical,
        Gap = Gap,
        Opacity = Opacity,
        SeparateVerticalLength = SeparateVerticalLength,
        MovementError = MovementError,
        MovementErrorScale = MovementErrorScale,
        ShootingError = ShootingError,
        FiringErrorScale = FiringErrorScale,
    };

    public CrosshairLines ToRuntime() => new()
    {
        Show = Show,
        Thickness = float.IsFinite(Thickness) ? Math.Clamp(Thickness, 0f, 20f) : 2f,
        Length = float.IsFinite(Length) ? Math.Clamp(Length, 0f, 40f) : 4f,
        LengthVertical = float.IsFinite(LengthVertical) ? Math.Clamp(LengthVertical, 0f, 40f) : 4f,
        Offset = float.IsFinite(Gap) ? Math.Clamp(Gap, 0f, 40f) : 2f,
        Opacity = float.IsFinite(Opacity) ? Math.Clamp(Opacity, 0f, 1f) : 1f,
        AllowVertScaling = SeparateVerticalLength,
        ShowMovementError = MovementError,
        MovementErrorScale = float.IsFinite(MovementErrorScale) ? Math.Clamp(MovementErrorScale, 0f, 5f) : 1f,
        ShowShootingError = ShootingError,
        FiringErrorScale = float.IsFinite(FiringErrorScale) ? Math.Clamp(FiringErrorScale, 0f, 5f) : 1f,
    };
}
