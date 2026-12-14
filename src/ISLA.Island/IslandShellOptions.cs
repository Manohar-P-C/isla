namespace ISLA.Island;

/// <summary>
/// Initial configuration model for the floating island shell.
/// </summary>
public sealed record IslandShellOptions(
    bool ShowOnTopEdge = true,
    bool ReducedMotion = false,
    double TopOffsetDip = 8.0);
