using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace RevitGeoSuite.FloorPlanExport.Core.Standards;

/// <summary>Document version metadata extracted from a saved <c>.rvt</c> file without opening Revit.</summary>
public sealed class RvtDocumentVersionInfo
{
    public RvtDocumentVersionInfo(
        Guid versionGuid,
        int numberOfSaves,
        string? revitFormat = null,
        string? revitBuild = null)
    {
        VersionGuid = versionGuid;
        NumberOfSaves = numberOfSaves;
        RevitFormat = revitFormat ?? string.Empty;
        RevitBuild = revitBuild ?? string.Empty;
    }

    public Guid VersionGuid { get; }

    public int NumberOfSaves { get; }

    public string RevitFormat { get; }

    public string RevitBuild { get; }

    public bool IsValid => VersionGuid != Guid.Empty && NumberOfSaves >= 0;
}

/// <summary>Result of extracting <see cref="RvtDocumentVersionInfo"/> from a <c>.rvt</c> file.</summary>
public sealed class RvtDocumentVersionReadResult
{
    public RvtDocumentVersionReadResult(
        bool succeeded,
        RvtDocumentVersionInfo? version,
        HandoverVerificationStatus failureStatus,
        string reason)
    {
        Succeeded = succeeded;
        Version = version;
        FailureStatus = failureStatus;
        Reason = reason ?? string.Empty;
    }

    public bool Succeeded { get; }

    public RvtDocumentVersionInfo? Version { get; }

    public HandoverVerificationStatus FailureStatus { get; }

    public string Reason { get; }

    public static RvtDocumentVersionReadResult Ok(RvtDocumentVersionInfo version) =>
        new(true, version, HandoverVerificationStatus.Valid, "Document version extracted successfully.");

    public static RvtDocumentVersionReadResult Fail(HandoverVerificationStatus status, string reason) =>
        new(false, null, status, reason);
}

/// <summary>
/// Abstraction for extracting <c>(VersionGUID, NumberOfSaves)</c> from a <c>.rvt</c> file without
/// opening the project in Revit. On Windows with Revit installed callers may supply an adapter over
/// <c>Autodesk.Revit.DB.BasicFileInfo.Extract(path).GetDocumentVersion()</c>; in pure C# / Linux CI
/// <see cref="Ole2BasicFileInfoReader"/> reads the OLE2/CFBF <c>BasicFileInfo</c> stream directly.
/// </summary>
public interface IRvtDocumentVersionReader
{
    RvtDocumentVersionReadResult TryRead(string rvtPath);
}

/// <summary>
/// Cross-platform pure-C# MS-CFB (OLE2 Compound File Binary Format, v3 &amp; v4) reader that extracts
/// Revit's <c>BasicFileInfo</c> stream and parses <c>Unique Document GUID</c> and
/// <c>Unique Document Increments</c> without requiring Revit to be installed or open.
/// </summary>
public sealed class Ole2BasicFileInfoReader : IRvtDocumentVersionReader
{
    public static Ole2BasicFileInfoReader Instance { get; } = new();

    private const uint EndOfChain = 0xFFFFFFFEu;
    private const uint FreeSect = 0xFFFFFFFFu;
    private const uint FatSect = 0xFFFFFFFDu;
    private const uint DifatSect = 0xFFFFFFFCu;
    private const uint NoStream = 0xFFFFFFFFu;
    private const int HeaderSize = 512;
    private const int DirectoryEntrySize = 128;
    private const int MaxStreamBytes = 16 * 1024 * 1024; // 16 MiB safety cap for BasicFileInfo

    private static readonly byte[] CfbSignature = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };

    private static readonly Regex GuidLinePattern = new(
        @"(?:Unique\s+Document\s+GUID|Document\s+Version\s+GUID|VersionGUID)\s*[:=]\s*\{?([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\}?",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex SavesLinePattern = new(
        @"(?:Unique\s+Document\s+Increments|Document\s+Increments?|Number\s*Of\s*Saves)\s*[:=]\s*(-?\d+)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex FormatLinePattern = new(
        @"^Format\s*:\s*(.+)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    private static readonly Regex BuildLinePattern = new(
        @"^Build\s*:\s*(.+)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Multiline);

    public RvtDocumentVersionReadResult TryRead(string rvtPath)
    {
        if (string.IsNullOrWhiteSpace(rvtPath) || !File.Exists(rvtPath))
        {
            return RvtDocumentVersionReadResult.Fail(
                HandoverVerificationStatus.UnreadableDocument,
                "The target .rvt project file could not be found.");
        }

        try
        {
            using FileStream stream = new(rvtPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return TryRead(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return RvtDocumentVersionReadResult.Fail(
                HandoverVerificationStatus.UnreadableDocument,
                $"Could not open .rvt file: {ex.Message}");
        }
    }

    public RvtDocumentVersionReadResult TryRead(Stream stream)
    {
        if (stream is null || !stream.CanRead || !stream.CanSeek)
        {
            return RvtDocumentVersionReadResult.Fail(
                HandoverVerificationStatus.UnreadableDocument,
                "Input .rvt stream is unreadable or non-seekable.");
        }

        if (!TryExtractBasicFileInfoBytes(stream, out byte[]? basicFileInfoBytes, out string error))
        {
            return RvtDocumentVersionReadResult.Fail(HandoverVerificationStatus.UnreadableDocument, error);
        }

        return ParseBasicFileInfoPayload(basicFileInfoBytes!);
    }

    /// <summary>Extracts the raw <c>BasicFileInfo</c> stream bytes from an OLE2/CFBF container.</summary>
    public static bool TryExtractBasicFileInfoBytes(Stream stream, out byte[]? payload, out string error)
    {
        payload = null;
        error = string.Empty;

        if (stream.Length < HeaderSize)
        {
            error = "File is too small to be a valid OLE2/CFBF .rvt container.";
            return false;
        }

        stream.Position = 0;
        byte[] header = new byte[HeaderSize];
        if (ReadExact(stream, header, 0, HeaderSize) != HeaderSize)
        {
            error = "Could not read OLE2/CFBF header.";
            return false;
        }

        for (int i = 0; i < CfbSignature.Length; i++)
        {
            if (header[i] != CfbSignature[i])
            {
                error = "File does not have a valid OLE2/CFBF signature.";
                return false;
            }
        }

        ushort byteOrder = ReadUInt16LE(header, 28);
        if (byteOrder != 0xFFFE)
        {
            error = "Unsupported OLE2/CFBF byte order marker.";
            return false;
        }

        ushort majorVersion = ReadUInt16LE(header, 26);
        ushort sectorShift = ReadUInt16LE(header, 30);
        ushort miniSectorShift = ReadUInt16LE(header, 32);

        if ((majorVersion == 3 && sectorShift != 9)
            || (majorVersion == 4 && sectorShift != 12)
            || (majorVersion != 3 && majorVersion != 4))
        {
            error = $"Unsupported OLE2/CFBF version ({majorVersion}) or sector shift ({sectorShift}).";
            return false;
        }

        if (miniSectorShift < 3 || miniSectorShift >= sectorShift)
        {
            error = $"Invalid OLE2/CFBF mini-sector shift ({miniSectorShift}).";
            return false;
        }

        int sectorSize = 1 << sectorShift;
        int miniSectorSize = 1 << miniSectorShift;
        uint firstDirectorySector = ReadUInt32LE(header, 48);
        uint miniStreamCutoff = ReadUInt32LE(header, 56);
        uint firstMiniFatSector = ReadUInt32LE(header, 60);
        uint numMiniFatSectors = ReadUInt32LE(header, 64);
        uint firstDifatSector = ReadUInt32LE(header, 68);
        uint numDifatSectors = ReadUInt32LE(header, 72);

        long maxSectorCount = Math.Max(0L, (stream.Length - sectorSize) / sectorSize) + 1;
        if (majorVersion == 3)
        {
            maxSectorCount = Math.Max(0L, (stream.Length - HeaderSize) / sectorSize);
        }

        // Collect FAT sector indices from header DIFAT (109 entries) + optional extended DIFAT chain.
        List<uint> fatSectorIndices = new();
        for (int i = 0; i < 109; i++)
        {
            uint sect = ReadUInt32LE(header, 76 + (i * 4));
            if (sect == FreeSect || sect == EndOfChain)
            {
                break;
            }

            fatSectorIndices.Add(sect);
        }

        if (numDifatSectors > 0 && firstDifatSector != EndOfChain && firstDifatSector != FreeSect)
        {
            HashSet<uint> visitedDifat = new();
            uint currentDifat = firstDifatSector;
            int entriesPerDifat = (sectorSize / 4) - 1;
            for (uint d = 0; d < numDifatSectors && currentDifat != EndOfChain && currentDifat != FreeSect; d++)
            {
                if (!visitedDifat.Add(currentDifat) || !TryReadSector(stream, currentDifat, sectorSize, out byte[] difatBuf))
                {
                    error = "Corrupt OLE2/CFBF DIFAT chain.";
                    return false;
                }

                for (int i = 0; i < entriesPerDifat; i++)
                {
                    uint sect = ReadUInt32LE(difatBuf, i * 4);
                    if (sect == FreeSect || sect == EndOfChain)
                    {
                        break;
                    }

                    fatSectorIndices.Add(sect);
                }

                currentDifat = ReadUInt32LE(difatBuf, entriesPerDifat * 4);
            }
        }

        if (fatSectorIndices.Count == 0)
        {
            error = "OLE2/CFBF container has no FAT sectors.";
            return false;
        }

        // Build FAT table.
        int intsPerSector = sectorSize / 4;
        uint[] fat = new uint[fatSectorIndices.Count * intsPerSector];
        for (int i = 0; i < fatSectorIndices.Count; i++)
        {
            if (!TryReadSector(stream, fatSectorIndices[i], sectorSize, out byte[] fatBuf))
            {
                error = "Corrupt OLE2/CFBF FAT sector.";
                return false;
            }

            for (int j = 0; j < intsPerSector; j++)
            {
                fat[(i * intsPerSector) + j] = ReadUInt32LE(fatBuf, j * 4);
            }
        }

        // Read directory stream.
        if (!TryReadRegularChain(stream, fat, firstDirectorySector, sectorSize, MaxStreamBytes, out byte[]? dirBytes))
        {
            error = "Could not read OLE2/CFBF directory stream.";
            return false;
        }

        int entryCount = dirBytes!.Length / DirectoryEntrySize;
        DirectoryRecord? rootEntry = null;
        DirectoryRecord? basicFileInfoEntry = null;

        for (int i = 0; i < entryCount; i++)
        {
            DirectoryRecord? rec = ParseDirectoryEntry(dirBytes, i * DirectoryEntrySize, majorVersion);
            if (rec == null)
            {
                continue;
            }

            if (rec.ObjectType == 5 && rootEntry == null)
            {
                rootEntry = rec;
            }

            if (rec.ObjectType == 2 && string.Equals(rec.Name, "BasicFileInfo", StringComparison.OrdinalIgnoreCase))
            {
                basicFileInfoEntry = rec;
            }
        }

        if (basicFileInfoEntry == null)
        {
            error = "The .rvt file does not contain a BasicFileInfo stream.";
            return false;
        }

        if (basicFileInfoEntry.StreamSize == 0 || basicFileInfoEntry.StreamSize > MaxStreamBytes)
        {
            error = $"BasicFileInfo stream size ({basicFileInfoEntry.StreamSize} bytes) is invalid.";
            return false;
        }

        int expectedSize = (int)basicFileInfoEntry.StreamSize;
        if (basicFileInfoEntry.StreamSize < miniStreamCutoff)
        {
            if (rootEntry == null || rootEntry.StartSector == EndOfChain || rootEntry.StartSector == FreeSect)
            {
                error = "BasicFileInfo resides in MiniStream, but Root Entry MiniStream is missing.";
                return false;
            }

            if (numMiniFatSectors == 0 || firstMiniFatSector == EndOfChain || firstMiniFatSector == FreeSect)
            {
                error = "BasicFileInfo resides in MiniStream, but MiniFAT is missing.";
                return false;
            }

            if (!TryReadRegularChain(stream, fat, firstMiniFatSector, sectorSize, MaxStreamBytes, out byte[]? miniFatBytes))
            {
                error = "Could not read OLE2/CFBF MiniFAT.";
                return false;
            }

            uint[] miniFat = new uint[miniFatBytes!.Length / 4];
            for (int i = 0; i < miniFat.Length; i++)
            {
                miniFat[i] = ReadUInt32LE(miniFatBytes, i * 4);
            }

            long rootLimit = Math.Min(Math.Max(rootEntry.StreamSize, expectedSize), MaxStreamBytes);
            if (!TryReadRegularChain(stream, fat, rootEntry.StartSector, sectorSize, (int)rootLimit, out byte[]? miniContainer))
            {
                error = "Could not read OLE2/CFBF Root Entry MiniStream.";
                return false;
            }

            if (!TryReadMiniChain(miniContainer!, miniFat, basicFileInfoEntry.StartSector, miniSectorSize, expectedSize, out payload))
            {
                error = "Could not read BasicFileInfo stream from OLE2/CFBF MiniStream.";
                return false;
            }

            return true;
        }

        if (!TryReadRegularChain(stream, fat, basicFileInfoEntry.StartSector, sectorSize, expectedSize, out payload))
        {
            error = "Could not read BasicFileInfo stream from OLE2/CFBF regular FAT chain.";
            return false;
        }

        return true;
    }

    /// <summary>Parses Revit's <c>BasicFileInfo</c> payload bytes (UTF-16LE with optional binary prefix, or UTF-8 fallback).</summary>
    public static RvtDocumentVersionReadResult ParseBasicFileInfoPayload(byte[] payload)
    {
        if (payload is null || payload.Length == 0)
        {
            return RvtDocumentVersionReadResult.Fail(
                HandoverVerificationStatus.InvalidDocumentVersion,
                "BasicFileInfo stream was empty.");
        }

        // Revit stores a short binary header (often 4-byte length/version + UTF-16LE text, or BOM FF FE).
        // Try both even and odd alignments in UTF-16LE, plus UTF-8 fallback.
        string[] candidates =
        {
            DecodeUtf16LeBestEffort(payload, 0),
            payload.Length > 1 ? DecodeUtf16LeBestEffort(payload, 1) : string.Empty,
            Encoding.UTF8.GetString(payload),
        };

        foreach (string text in candidates)
        {
            if (TryParseText(text, out RvtDocumentVersionInfo? info, out bool sawNegativeSaves))
            {
                return RvtDocumentVersionReadResult.Ok(info!);
            }

            if (sawNegativeSaves)
            {
                return RvtDocumentVersionReadResult.Fail(
                    HandoverVerificationStatus.InvalidDocumentVersion,
                    "BasicFileInfo reported an invalid negative save count.");
            }
        }

        return RvtDocumentVersionReadResult.Fail(
            HandoverVerificationStatus.InvalidDocumentVersion,
            "BasicFileInfo stream did not contain a valid Unique Document GUID and Unique Document Increments.");
    }

    private static bool TryParseText(string text, out RvtDocumentVersionInfo? info, out bool sawNegativeSaves)
    {
        info = null;
        sawNegativeSaves = false;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        Match guidMatch = GuidLinePattern.Match(text);
        Match savesMatch = SavesLinePattern.Match(text);
        if (!guidMatch.Success || !savesMatch.Success)
        {
            return false;
        }

        if (!Guid.TryParse(guidMatch.Groups[1].Value, out Guid versionGuid) || versionGuid == Guid.Empty)
        {
            return false;
        }

        if (!int.TryParse(savesMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int saves))
        {
            return false;
        }

        if (saves < 0)
        {
            sawNegativeSaves = true;
            return false;
        }

        Match formatMatch = FormatLinePattern.Match(text);
        Match buildMatch = BuildLinePattern.Match(text);
        string format = formatMatch.Success ? formatMatch.Groups[1].Value.Trim() : string.Empty;
        string build = buildMatch.Success ? buildMatch.Groups[1].Value.Trim() : string.Empty;

        info = new RvtDocumentVersionInfo(versionGuid, saves, format, build);
        return true;
    }

    private static string DecodeUtf16LeBestEffort(byte[] bytes, int offset)
    {
        int available = bytes.Length - offset;
        int evenLength = available - (available % 2);
        if (evenLength <= 0)
        {
            return string.Empty;
        }

        return Encoding.Unicode.GetString(bytes, offset, evenLength);
    }

    private static bool TryReadRegularChain(
        Stream stream,
        uint[] fat,
        uint startSector,
        int sectorSize,
        int maxOrTargetBytes,
        out byte[]? result)
    {
        result = null;
        if (startSector == EndOfChain || startSector == FreeSect || startSector >= fat.Length)
        {
            return false;
        }

        using MemoryStream output = new();
        HashSet<uint> visited = new();
        uint current = startSector;
        int remaining = maxOrTargetBytes;

        while (current != EndOfChain && current != FreeSect)
        {
            if (current >= fat.Length || current == FatSect || current == DifatSect || !visited.Add(current))
            {
                return false;
            }

            if (!TryReadSector(stream, current, sectorSize, out byte[] buffer))
            {
                return false;
            }

            int toCopy = Math.Min(buffer.Length, remaining);
            if (toCopy > 0)
            {
                output.Write(buffer, 0, toCopy);
                remaining -= toCopy;
            }

            if (remaining <= 0)
            {
                break;
            }

            current = fat[current];
        }

        result = output.ToArray();
        return result.Length > 0;
    }

    private static bool TryReadMiniChain(
        byte[] miniContainer,
        uint[] miniFat,
        uint startMiniSector,
        int miniSectorSize,
        int targetBytes,
        out byte[]? result)
    {
        result = null;
        if (startMiniSector == EndOfChain || startMiniSector == FreeSect || startMiniSector >= miniFat.Length)
        {
            return false;
        }

        using MemoryStream output = new(targetBytes);
        HashSet<uint> visited = new();
        uint current = startMiniSector;
        int remaining = targetBytes;

        while (current != EndOfChain && current != FreeSect && remaining > 0)
        {
            if (current >= miniFat.Length || !visited.Add(current))
            {
                return false;
            }

            long offset = (long)current * miniSectorSize;
            if (offset < 0 || offset + miniSectorSize > miniContainer.Length)
            {
                return false;
            }

            int toCopy = Math.Min(miniSectorSize, remaining);
            output.Write(miniContainer, (int)offset, toCopy);
            remaining -= toCopy;
            current = miniFat[current];
        }

        if (remaining > 0)
        {
            return false;
        }

        result = output.ToArray();
        return true;
    }

    private static bool TryReadSector(Stream stream, uint sectorIndex, int sectorSize, out byte[] buffer)
    {
        buffer = new byte[sectorSize];
        long offset = ((long)sectorIndex + 1L) * sectorSize;
        if (offset < 0 || offset >= stream.Length)
        {
            return false;
        }

        stream.Position = offset;
        int read = ReadExact(stream, buffer, 0, sectorSize);
        // Allow final sector to be shorter only if at EOF; require at least 1 byte.
        return read > 0;
    }

    private static DirectoryRecord? ParseDirectoryEntry(byte[] data, int offset, ushort majorVersion)
    {
        if (offset + DirectoryEntrySize > data.Length)
        {
            return null;
        }

        byte objectType = data[offset + 66];
        if (objectType == 0)
        {
            return null;
        }

        ushort nameByteLength = ReadUInt16LE(data, offset + 64);
        if (nameByteLength < 2 || nameByteLength > 64 || (nameByteLength % 2) != 0)
        {
            return null;
        }

        // Exclude trailing UTF-16LE null terminator (2 bytes).
        string name = Encoding.Unicode.GetString(data, offset, nameByteLength - 2);
        uint startSector = ReadUInt32LE(data, offset + 116);
        ulong rawSize = majorVersion == 3
            ? ReadUInt32LE(data, offset + 120)
            : ReadUInt64LE(data, offset + 120);

        return new DirectoryRecord(name, objectType, startSector, (long)Math.Min(rawSize, (ulong)long.MaxValue));
    }

    private static int ReadExact(Stream stream, byte[] buffer, int offset, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = stream.Read(buffer, offset + total, count - total);
            if (n <= 0)
            {
                break;
            }

            total += n;
        }

        return total;
    }

    private static ushort ReadUInt16LE(byte[] data, int offset) =>
        (ushort)(data[offset] | (data[offset + 1] << 8));

    private static uint ReadUInt32LE(byte[] data, int offset) =>
        (uint)(data[offset]
            | (data[offset + 1] << 8)
            | (data[offset + 2] << 16)
            | (data[offset + 3] << 24));

    private static ulong ReadUInt64LE(byte[] data, int offset)
    {
        uint lo = ReadUInt32LE(data, offset);
        uint hi = ReadUInt32LE(data, offset + 4);
        return lo | ((ulong)hi << 32);
    }

    private sealed class DirectoryRecord
    {
        public DirectoryRecord(string name, byte objectType, uint startSector, long streamSize)
        {
            Name = name;
            ObjectType = objectType;
            StartSector = startSector;
            StreamSize = streamSize;
        }

        public string Name { get; }

        public byte ObjectType { get; }

        public uint StartSector { get; }

        public long StreamSize { get; }
    }
}

/// <summary>
/// Minimal MS-CFB (OLE2) v3/v4 binary container writer for generating deterministic synthetic
/// <c>.rvt</c> fixtures containing a <c>BasicFileInfo</c> stream (in either MiniStream or regular
/// FAT storage) for cross-platform unit tests and verification tooling.
/// </summary>
public static class Ole2BasicFileInfoFixtureWriter
{
    private const uint EndOfChain = 0xFFFFFFFEu;
    private const uint FreeSect = 0xFFFFFFFFu;
    private const uint FatSect = 0xFFFFFFFDu;
    private const uint NoStream = 0xFFFFFFFFu;
    private const uint MiniStreamCutoff = 4096u;
    private const int MiniSectorSize = 64;

    private static readonly byte[] CfbSignature = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };

    /// <summary>Builds a Revit-formatted UTF-16LE <c>BasicFileInfo</c> payload with optional binary prefix.</summary>
    public static byte[] BuildBasicFileInfoPayload(
        Guid versionGuid,
        int numberOfSaves,
        string revitFormat = "2024",
        string revitBuild = "20240508_1515(x64)",
        bool includeBinaryPrefix = true,
        int padToMinBytes = 0)
    {
        StringBuilder sb = new();
        sb.Append("Worksharing: Not enabled\r\n");
        sb.Append("Username: \r\n");
        sb.Append("Central Model Path: \r\n");
        sb.Append("Format: ").Append(revitFormat).Append("\r\n");
        sb.Append("Build: ").Append(revitBuild).Append("\r\n");
        sb.Append("Last Save Path: model.rvt\r\n");
        sb.Append("Open Access: Default\r\n");
        sb.Append("Locale when saved: ENU\r\n");
        sb.Append("Unique Document GUID: ").Append(versionGuid.ToString("D")).Append("\r\n");
        sb.Append("Unique Document Increments: ").Append(numberOfSaves.ToString(CultureInfo.InvariantCulture)).Append("\r\n");

        byte[] utf16 = Encoding.Unicode.GetBytes(sb.ToString());
        using MemoryStream ms = new();
        if (includeBinaryPrefix)
        {
            // Simulate Revit's 4-byte little-endian prefix + UTF-16LE BOM.
            byte[] prefix = { 0x04, 0x00, 0x00, 0x00, 0xFF, 0xFE };
            ms.Write(prefix, 0, prefix.Length);
        }

        ms.Write(utf16, 0, utf16.Length);
        while (ms.Length < padToMinBytes)
        {
            ms.WriteByte(0x20);
            ms.WriteByte(0x00);
        }

        return ms.ToArray();
    }

    /// <summary>
    /// Creates a valid OLE2/CFBF container byte array holding a <c>BasicFileInfo</c> stream
    /// (stored in MiniStream when &lt; 4096 bytes, or regular FAT sectors when &gt;= 4096 bytes).
    /// </summary>
    public static byte[] BuildCompoundFile(byte[]? basicFileInfoPayload, ushort majorVersion = 3, string streamName = "BasicFileInfo")
    {
        if (majorVersion != 3 && majorVersion != 4)
        {
            throw new ArgumentOutOfRangeException(nameof(majorVersion), "Major version must be 3 or 4.");
        }

        int sectorSize = majorVersion == 3 ? 512 : 4096;
        ushort sectorShift = (ushort)(majorVersion == 3 ? 9 : 12);

        List<byte[]> sectors = new();
        List<uint> fatEntries = new();

        uint AllocateSector(byte[] data)
        {
            byte[] padded = new byte[sectorSize];
            Buffer.BlockCopy(data, 0, padded, 0, Math.Min(data.Length, sectorSize));
            uint idx = (uint)sectors.Count;
            sectors.Add(padded);
            fatEntries.Add(EndOfChain);
            return idx;
        }

        // Sector 0: FAT sector (placeholder filled at the end).
        uint fatSectorIndex = AllocateSector(Array.Empty<byte>());
        fatEntries[(int)fatSectorIndex] = FatSect;

        // Sector 1: Directory sector (placeholder filled once stream locations are known).
        uint dirSectorIndex = AllocateSector(Array.Empty<byte>());

        uint firstMiniFatSector = EndOfChain;
        uint numMiniFatSectors = 0;
        uint rootStartSector = EndOfChain;
        long rootSize = 0;

        bool hasStream = basicFileInfoPayload != null && basicFileInfoPayload.Length > 0;
        uint streamStartSector = EndOfChain;
        long streamSize = hasStream ? basicFileInfoPayload!.Length : 0;

        if (hasStream && basicFileInfoPayload!.Length < MiniStreamCutoff)
        {
            // Store inside MiniStream + MiniFAT.
            int miniCount = (basicFileInfoPayload.Length + MiniSectorSize - 1) / MiniSectorSize;
            byte[] miniStreamData = new byte[miniCount * MiniSectorSize];
            Buffer.BlockCopy(basicFileInfoPayload, 0, miniStreamData, 0, basicFileInfoPayload.Length);

            // Write MiniStream into regular sectors.
            int regularCount = (miniStreamData.Length + sectorSize - 1) / sectorSize;
            uint prev = EndOfChain;
            for (int i = 0; i < regularCount; i++)
            {
                byte[] chunk = new byte[sectorSize];
                int copyLen = Math.Min(sectorSize, miniStreamData.Length - (i * sectorSize));
                Buffer.BlockCopy(miniStreamData, i * sectorSize, chunk, 0, copyLen);
                uint sect = AllocateSector(chunk);
                if (i == 0)
                {
                    rootStartSector = sect;
                }
                else
                {
                    fatEntries[(int)prev] = sect;
                }

                prev = sect;
            }

            rootSize = miniStreamData.Length;

            // Write MiniFAT sector.
            byte[] miniFatBuf = new byte[sectorSize];
            for (int i = 0; i < sectorSize / 4; i++)
            {
                WriteUInt32LE(miniFatBuf, i * 4, FreeSect);
            }

            for (int i = 0; i < miniCount; i++)
            {
                WriteUInt32LE(miniFatBuf, i * 4, i + 1 < miniCount ? (uint)(i + 1) : EndOfChain);
            }

            firstMiniFatSector = AllocateSector(miniFatBuf);
            numMiniFatSectors = 1;
            streamStartSector = 0;
        }
        else if (hasStream)
        {
            // Store in regular FAT chain.
            int regularCount = (basicFileInfoPayload!.Length + sectorSize - 1) / sectorSize;
            uint prev = EndOfChain;
            for (int i = 0; i < regularCount; i++)
            {
                byte[] chunk = new byte[sectorSize];
                int copyLen = Math.Min(sectorSize, basicFileInfoPayload.Length - (i * sectorSize));
                Buffer.BlockCopy(basicFileInfoPayload, i * sectorSize, chunk, 0, copyLen);
                uint sect = AllocateSector(chunk);
                if (i == 0)
                {
                    streamStartSector = sect;
                }
                else
                {
                    fatEntries[(int)prev] = sect;
                }

                prev = sect;
            }
        }

        // Populate directory sector (Entry 0 = Root Entry, Entry 1 = BasicFileInfo).
        byte[] dirBuf = sectors[(int)dirSectorIndex];
        WriteDirectoryEntry(dirBuf, 0, "Root Entry", objectType: 5, childDid: hasStream ? 1u : NoStream, startSector: rootStartSector, size: (ulong)rootSize);
        if (hasStream)
        {
            WriteDirectoryEntry(dirBuf, 128, streamName, objectType: 2, childDid: NoStream, startSector: streamStartSector, size: (ulong)streamSize);
        }

        // Populate FAT sector.
        byte[] fatBuf = sectors[(int)fatSectorIndex];
        for (int i = 0; i < sectorSize / 4; i++)
        {
            uint val = i < fatEntries.Count ? fatEntries[i] : FreeSect;
            WriteUInt32LE(fatBuf, i * 4, val);
        }

        // Build header (512 bytes for v3, 4096 bytes for v4).
        byte[] header = new byte[sectorSize];
        Buffer.BlockCopy(CfbSignature, 0, header, 0, CfbSignature.Length);
        WriteUInt16LE(header, 24, majorVersion == 3 ? (ushort)0x003E : (ushort)0x003E); // MinorVersion
        WriteUInt16LE(header, 26, majorVersion);
        WriteUInt16LE(header, 28, 0xFFFE); // ByteOrder
        WriteUInt16LE(header, 30, sectorShift);
        WriteUInt16LE(header, 32, 6); // MiniSectorShift (64 bytes)
        WriteUInt32LE(header, 40, majorVersion == 4 ? 1u : 0u); // NumDirectorySectors (v4)
        WriteUInt32LE(header, 44, 1u); // NumFatSectors
        WriteUInt32LE(header, 48, dirSectorIndex);
        WriteUInt32LE(header, 56, MiniStreamCutoff);
        WriteUInt32LE(header, 60, firstMiniFatSector);
        WriteUInt32LE(header, 64, numMiniFatSectors);
        WriteUInt32LE(header, 68, EndOfChain); // FirstDifatSector
        WriteUInt32LE(header, 72, 0u); // NumDifatSectors

        for (int i = 0; i < 109; i++)
        {
            WriteUInt32LE(header, 76 + (i * 4), i == 0 ? fatSectorIndex : FreeSect);
        }

        using MemoryStream output = new();
        output.Write(header, 0, header.Length);
        foreach (byte[] sector in sectors)
        {
            output.Write(sector, 0, sector.Length);
        }

        return output.ToArray();
    }

    private static void WriteDirectoryEntry(
        byte[] buffer,
        int offset,
        string name,
        byte objectType,
        uint childDid,
        uint startSector,
        ulong size)
    {
        byte[] nameBytes = Encoding.Unicode.GetBytes(name + "\0");
        Buffer.BlockCopy(nameBytes, 0, buffer, offset, Math.Min(64, nameBytes.Length));
        WriteUInt16LE(buffer, offset + 64, (ushort)Math.Min(64, nameBytes.Length));
        buffer[offset + 66] = objectType;
        buffer[offset + 67] = 1; // ColorFlag: black
        WriteUInt32LE(buffer, offset + 68, NoStream); // LeftSibling
        WriteUInt32LE(buffer, offset + 72, NoStream); // RightSibling
        WriteUInt32LE(buffer, offset + 76, childDid);
        WriteUInt32LE(buffer, offset + 116, startSector);
        WriteUInt32LE(buffer, offset + 120, (uint)(size & 0xFFFFFFFFUL));
        WriteUInt32LE(buffer, offset + 124, (uint)((size >> 32) & 0xFFFFFFFFUL));
    }

    private static void WriteUInt16LE(byte[] buffer, int offset, ushort value)
    {
        buffer[offset] = (byte)(value & 0xFF);
        buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
    }

    private static void WriteUInt32LE(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value & 0xFF);
        buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
        buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
        buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
    }
}
