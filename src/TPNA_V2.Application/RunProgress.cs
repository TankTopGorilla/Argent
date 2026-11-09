namespace TPNA_V2.Application;

/// <summary>
/// One step of a prototype run, as observed by a host UI. Phases are reported in pipeline order:
/// <c>resolving</c>, <c>recognizing</c>, <c>grouping</c>, <c>nesting</c> (once per job), <c>writing</c>.
/// <see cref="Detail"/> carries the phase-specific context (folder, part count, job id).
/// </summary>
public sealed record RunProgress(string Phase, string? Detail = null);
