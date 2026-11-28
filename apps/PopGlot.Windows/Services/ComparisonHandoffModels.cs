namespace PopGlot.Windows.Services;

/// <summary>
/// Carries one comparison engine slot's live/completed snapshot when expanding
/// from the floating translation panel into the main window workbench.
/// </summary>
internal sealed record ComparisonSlotTransferItem(
    ComparisonEngineRef Reference,
    string EngineName,
    string? ShortDetail,
    string Text,
    ComparisonSlotStage Stage,
    ulong? ElapsedMs = null,
    string? Explanation = null,
    string? ErrorMessage = null);
