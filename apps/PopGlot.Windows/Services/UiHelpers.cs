namespace PopGlot.Windows.Services;

/// <summary>Status tone for UI status badges and feedback.</summary>
internal enum StatusTone
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>Shared clipboard helper with a test seam.</summary>
internal static class UiHelpers
{
    /// <summary>
    /// Test seam: replaces the system clipboard writer so UI copy actions can
    /// be verified without touching the real clipboard.
    /// </summary>
    internal static Func<string?, Task<bool>>? ClipboardWriterOverride { get; set; }

    internal static Task<bool> CopyToClipboardAsync(string? text) =>
        ClipboardWriterOverride is { } writer
            ? writer(text)
            : WindowsSelectionClipboardAdapter.TryWriteTextAsync(text);
}
