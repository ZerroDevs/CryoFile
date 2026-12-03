namespace CryoFile.Models;

/// <summary>
/// Represents Windows virtual memory & SSD-wear management settings.
/// </summary>
public sealed record MemoryTweaksState(
    bool ClearPageFileAtShutdown,
    bool DisablePagingExecutive,
    bool? MemoryCompressionEnabled);
