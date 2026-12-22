public record SavedState(
    string StatusHash,
    string AddressHash,
    DateTimeOffset CheckedAtUtc,
    string ProcessStage = "",
    string ProcessStatus = "",
    string ProcessSummary = "",
    string[]? ProcessDetails = null,
    bool? AddressChangedFromPrevious = null);
