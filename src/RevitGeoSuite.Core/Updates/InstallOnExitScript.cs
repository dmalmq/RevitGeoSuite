using System;
using System.Globalization;
using System.Text;

namespace RevitGeoSuite.Core.Updates;

/// <summary>
/// The PowerShell the add-in starts as Revit shuts down. It waits for Revit to exit, holds the
/// installer open against writes, checks its SHA-256 against the bytes whose signature checked,
/// and only then runs it. Windows asks for administrator approval as the installer starts.
/// </summary>
public static class InstallOnExitScript
{
    /// <summary>Inno Setup: progress only, no wizard pages, no restart.</summary>
    public const string InstallerArguments = "/SILENT /SP- /NORESTART";

    public static string Build(int revitProcessId, VerifiedInstaller installer)
    {
        string path = Quote(installer.Path);
        string signature = Quote(installer.Path + ".minisig");
        return string.Join(
            "\n",
            "$ErrorActionPreference = 'Stop'",
            string.Format(CultureInfo.InvariantCulture, "Wait-Process -Id {0} -ErrorAction SilentlyContinue", revitProcessId),
            $"$path = {path}",
            "$file = [System.IO.File]::Open($path, 'Open', 'Read', 'Read')",
            "try {",
            "  $sha = [System.Security.Cryptography.SHA256]::Create()",
            "  $hash = [System.BitConverter]::ToString($sha.ComputeHash($file)).Replace('-', '')",
            $"  if ($hash -ne {Quote(installer.Sha256)}) {{ exit 1 }}",
            $"  $setup = Start-Process -FilePath $path -ArgumentList {Quote(InstallerArguments)} -Verb RunAs -Wait -PassThru",
            "} finally {",
            "  $file.Dispose()",
            "}",
            $"if ($setup.ExitCode -eq 0) {{ Remove-Item -LiteralPath $path, {signature} -ErrorAction SilentlyContinue }}");
    }

    /// <summary>The script as <c>powershell.exe -EncodedCommand</c> takes it, which needs no quoting.</summary>
    public static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    // PowerShell ends a single-quoted string at any of these quote marks, and reads each one doubled as itself.
    private static string Quote(string text)
    {
        var quoted = new StringBuilder("'");
        foreach (char c in text)
        {
            quoted.Append(c);
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
            {
                quoted.Append(c);
            }
        }

        return quoted.Append('\'').ToString();
    }
}
