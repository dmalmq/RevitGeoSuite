using System;
using System.Globalization;
using System.Text;
using RevitGeoSuite.FloorPlanExport.Core.Standards;

namespace KanizuReceiptVerifier;

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        string? rvtPath = null;
        string? receiptPath = null;
        string? atUtcText = null;
        bool strictNoWaivers = false;
        bool jsonOutput = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            switch (arg)
            {
                case "--rvt" when i + 1 < args.Length:
                    rvtPath = args[++i];
                    break;
                case "--receipt" when i + 1 < args.Length:
                    receiptPath = args[++i];
                    break;
                case "--at-utc" when i + 1 < args.Length:
                    atUtcText = args[++i];
                    break;
                case "--strict-no-waivers":
                    strictNoWaivers = true;
                    break;
                case "--json":
                    jsonOutput = true;
                    break;
                case "-h":
                case "--help":
                    PrintUsage();
                    return 0;
                default:
                    Console.Error.WriteLine($"Unknown or incomplete argument: {arg}");
                    PrintUsage();
                    return 1;
            }
        }

        if (string.IsNullOrWhiteSpace(rvtPath) || string.IsNullOrWhiteSpace(receiptPath))
        {
            Console.Error.WriteLine("Both --rvt <path.rvt> and --receipt <handover-receipt.json> are required.");
            PrintUsage();
            return 1;
        }

        DateTime verifiedUtc = DateTime.UtcNow;
        if (!string.IsNullOrWhiteSpace(atUtcText))
        {
            if (!DateTimeOffset.TryParse(
                atUtcText!.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out DateTimeOffset parsed))
            {
                Console.Error.WriteLine($"Invalid --at-utc timestamp: '{atUtcText}'. Use ISO-8601 UTC (e.g. 2026-06-01T00:00:00Z).");
                return 1;
            }

            verifiedUtc = parsed.UtcDateTime;
        }

        HandoverVerificationResult result = HandoverReceiptVerifier.VerifyFile(
            receiptPath!,
            rvtPath!,
            verifiedUtc: verifiedUtc,
            versionReader: Ole2BasicFileInfoReader.Instance,
            allowPassWithWaivers: !strictNoWaivers);

        if (jsonOutput)
        {
            Console.Write(result.ToJson(indented: true));
        }
        else
        {
            string verdictText = result.ReceiptVerdict.HasValue
                ? HandoverReceipt.VerdictText(result.ReceiptVerdict.Value)
                : "(unknown)";
            Console.WriteLine(result.IsValid
                ? $"VALID / 検証合格  [{verdictText}]"
                : $"INVALID / 検証不合格  [{result.Status}]");
            Console.WriteLine($"Reason / 理由: {result.Reason}");
            if (result.DocumentVersionGuid.HasValue)
            {
                Console.WriteLine($"DocumentVersion GUID: {result.DocumentVersionGuid.Value:D}");
            }

            if (result.NumberOfSaves.HasValue)
            {
                Console.WriteLine($"Number of saves / 保存回数: {result.NumberOfSaves.Value}");
            }

            if (result.ActiveWaiverRuleIds.Count > 0)
            {
                Console.WriteLine($"Active waivers / 有効免除: {string.Join(", ", result.ActiveWaiverRuleIds)}");
            }

            if (result.ExpiredWaiverRuleIds.Count > 0)
            {
                Console.WriteLine($"Expired waivers / 期限切れ免除: {string.Join(", ", result.ExpiredWaiverRuleIds)}");
            }

            if (result.FailedRuleIds.Count > 0)
            {
                Console.WriteLine($"Failing rules / 不合格ルール: {string.Join(", ", result.FailedRuleIds)}");
            }
        }

        return result.IsValid ? 0 : 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("KanizuReceiptVerifier — Zero-Open .rvt Handover Receipt Verifier / ゼロオープン .rvt レシート検証ツール");
        Console.WriteLine("Usage:");
        Console.WriteLine("  KanizuReceiptVerifier --rvt <model.rvt> --receipt <handover-receipt.json> [--at-utc <ISO-8601>] [--strict-no-waivers] [--json]");
        Console.WriteLine("Exit codes:");
        Console.WriteLine("  0 = Valid (PASS or active PASS_WITH_WAIVERS)");
        Console.WriteLine("  1 = CLI usage / argument error");
        Console.WriteLine("  2 = Verification failed (tampered hash, GUID/save mismatch, FAIL verdict, expired waiver, or unreadable .rvt)");
    }
}
