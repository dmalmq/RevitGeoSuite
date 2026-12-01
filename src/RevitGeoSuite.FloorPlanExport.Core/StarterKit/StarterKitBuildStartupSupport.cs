using System;
using System.IO;
using System.Linq;
using System.Text;

namespace RevitGeoSuite.FloorPlanExport.Core.StarterKit;

/// <summary>
/// Pure-C# helper for unattended <c>Build-StarterKit.ps1</c> auto-execution triggered during Revit
/// <c>ApplicationInitialized</c> when <see cref="StarterKitBuildConfig.DefaultConfigEnvironmentVariable"/> is set.
/// </summary>
public static class StarterKitBuildStartupSupport
{
    public const string AutoRunEnvironmentVariable = "KANIZU_STARTER_KIT_AUTORUN";
    public const string ErrorSummaryFileName = "starter-kit-build-error.txt";

    /// <summary>
    /// Normalizes the environment variable value; returns <c>null</c> when unset or whitespace so
    /// normal interactive Revit startup performs zero unattended build work.
    /// </summary>
    public static string? NormalizeConfigPath(string? rawEnvValue) =>
        string.IsNullOrWhiteSpace(rawEnvValue) ? null : rawEnvValue!.Trim();

    /// <summary>
    /// Returns <c>true</c> only when <see cref="AutoRunEnvironmentVariable"/> is explicitly opted in
    /// (<c>1</c>, <c>true</c>, or <c>yes</c>, case-insensitive). Keeping auto-run opt-in prevents
    /// journal-driven runs (<c>-JournalPath</c>) from colliding with the <c>ApplicationInitialized</c> hook.
    /// </summary>
    public static bool IsAutoRunEnabled(string? rawAutoRunValue)
    {
        if (string.IsNullOrWhiteSpace(rawAutoRunValue))
        {
            return false;
        }

        string trimmed = rawAutoRunValue!.Trim();
        return string.Equals(trimmed, "1", StringComparison.Ordinal)
            || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves the Starter Kit config path for unattended startup auto-execution.
    /// Returns <c>null</c> unless BOTH <see cref="AutoRunEnvironmentVariable"/> is enabled AND
    /// <see cref="StarterKitBuildConfig.DefaultConfigEnvironmentVariable"/> is non-empty.
    /// </summary>
    public static string? ResolveAutoRunConfigPath(string? rawConfigEnvValue, string? rawAutoRunEnvValue) =>
        IsAutoRunEnabled(rawAutoRunEnvValue) ? NormalizeConfigPath(rawConfigEnvValue) : null;

    /// <summary>
    /// Resolves the sibling <c>starter-kit-build-error.txt</c> path beside <paramref name="configPath"/>.
    /// </summary>
    public static string GetErrorSummaryPath(string configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath))
        {
            throw new ArgumentException("Config path cannot be empty.", nameof(configPath));
        }

        string fullConfigPath = Path.GetFullPath(configPath.Trim());
        string? directory = Path.GetDirectoryName(fullConfigPath);
        return string.IsNullOrEmpty(directory)
            ? ErrorSummaryFileName
            : Path.Combine(directory, ErrorSummaryFileName);
    }

    /// <summary>Formats a concise failure summary when a Starter Kit verification gate fails.</summary>
    public static string FormatVerificationFailure(
        string configPath,
        StarterKitBuildVerificationReport report,
        string buildReportPath)
    {
        if (report is null)
        {
            throw new ArgumentNullException(nameof(report));
        }

        StringBuilder sb = new();
        sb.Append("Kanizu Starter Kit unattended build verification failed.\n");
        sb.Append("RevitYear: ").Append(report.RevitYear).Append('\n');
        sb.Append("KitVersion: ").Append(report.KitVersion).Append('\n');
        sb.Append("ConfigPath: ").Append(configPath ?? string.Empty).Append('\n');
        sb.Append("BuildReportPath: ").Append(buildReportPath ?? string.Empty).Append('\n');
        sb.Append("ManifestDiffs: ").Append(report.DiffCount).Append('\n');
        sb.Append("RfaLintErrors: ").Append(report.RfaLintErrorCount).Append('\n');
        sb.Append("FileSizeBudgetPassed: ").Append(report.FileSizeBudgetPassed).Append('\n');
        sb.Append("ZeroIdentityVerified: ").Append(report.ZeroIdentityVerified).Append('\n');
        sb.Append("ZeroWorksetsVerified: ").Append(report.ZeroWorksetsVerified).Append('\n');

        if (report.Errors.Count > 0)
        {
            sb.Append("\nErrors:\n");
            foreach (string err in report.Errors.Take(20))
            {
                sb.Append("- ").Append(err).Append('\n');
            }
        }

        if (report.ManifestComparison.Findings.Count > 0)
        {
            sb.Append("\nManifest Diffs (first 20):\n");
            foreach (ManifestDiffFinding finding in report.ManifestComparison.Findings.Take(20))
            {
                sb.Append("- [").Append(finding.Kind).Append("] ")
                    .Append(finding.Section).Append('/').Append(finding.Key)
                    .Append(": ").Append(finding.Message).Append('\n');
            }
        }

        return sb.ToString();
    }

    /// <summary>Formats a concise failure summary for an unhandled exception during unattended build.</summary>
    public static string FormatExceptionFailure(string configPath, Exception exception)
    {
        if (exception is null)
        {
            throw new ArgumentNullException(nameof(exception));
        }

        StringBuilder sb = new();
        sb.Append("Kanizu Starter Kit unattended build threw an unhandled exception.\n");
        sb.Append("ConfigPath: ").Append(configPath ?? string.Empty).Append('\n');
        sb.Append("Exception: ").Append(exception.GetType().FullName).Append(": ").Append(exception.Message).Append('\n');
        if (exception.InnerException != null)
        {
            sb.Append("InnerException: ")
                .Append(exception.InnerException.GetType().FullName).Append(": ")
                .Append(exception.InnerException.Message).Append('\n');
        }

        if (!string.IsNullOrWhiteSpace(exception.StackTrace))
        {
            sb.Append("\nStackTrace:\n").Append(exception.StackTrace!.Replace("\r\n", "\n")).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>Writes the UTF-8 (no BOM, LF) error summary beside <paramref name="configPath"/>.</summary>
    public static string WriteErrorSummary(string configPath, string errorSummary)
    {
        string errorPath = GetErrorSummaryPath(configPath);
        string? directory = Path.GetDirectoryName(errorPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        UTF8Encoding utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(errorPath, (errorSummary ?? string.Empty).Replace("\r\n", "\n"), utf8NoBom);
        return errorPath;
    }
}
