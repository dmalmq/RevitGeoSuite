using System;

namespace RevitGeoSuite.Verticals.Diagnostics;

public enum VerticalDiagnosticSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>
/// Structured diagnostic emitted during topology construction or plan projection.
/// </summary>
public sealed class VerticalDiagnostic
{
    public VerticalDiagnostic(
        VerticalDiagnosticSeverity severity,
        string code,
        string message,
        string? elementId = null)
    {
        Severity = severity;
        Code = code ?? throw new ArgumentNullException(nameof(code));
        Message = message ?? throw new ArgumentNullException(nameof(message));
        ElementId = elementId;
    }

    public VerticalDiagnosticSeverity Severity { get; }

    public string Code { get; }

    public string Message { get; }

    public string? ElementId { get; }
}
