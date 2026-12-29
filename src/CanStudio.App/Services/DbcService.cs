using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CanStudio.Models;

namespace CanStudio.Services;

public static class DbcService
{
    private const uint ExtendedIdFlag = 0x80000000u;

    private static readonly Regex VersionRegex = new(@"^\s*VERSION\s+""(?<ver>.*)""", RegexOptions.Compiled);
    private static readonly Regex NodesRegex = new(@"^\s*BU_\s*:(?<nodes>.*)$", RegexOptions.Compiled);
    private static readonly Regex MessageRegex = new(
        @"^\s*BO_\s+(?<id>\d+)\s+(?<name>[A-Za-z0-9_]+)\s*:\s*(?<dlc>\d+)\s+(?<tx>[A-Za-z0-9_]+)\s*$",
        RegexOptions.Compiled);
    private static readonly Regex SignalRegex = new(
        @"^\s*SG_\s+(?<name>[A-Za-z0-9_]+)(?:\s+(?<mux>M|m\d+))?\s*:\s*(?<start>\d+)\|(?<len>\d+)@(?<order>[01])(?<sign>[+-])\s*\(\s*(?<factor>[^,]+)\s*,\s*(?<offset>[^)]+)\s*\)\s*\[\s*(?<min>[^|]+)\s*\|\s*(?<max>[^\]]+)\s*\]\s*""(?<unit>[^""]*)""\s*(?<rx>.*)$",
        RegexOptions.Compiled);
    private static readonly Regex SigValTypeRegex = new(
        @"^\s*SIG_VALTYPE_\s+(?<id>\d+)\s+(?<sig>[A-Za-z0-9_]+)\s*:\s*(?<type>[012])\s*;",
        RegexOptions.Compiled);
    private static readonly Regex ValRegex = new(
        @"^\s*VAL_\s+(?<id>\d+)\s+(?<sig>[A-Za-z0-9_]+)\s+(?<pairs>.+?)\s*;\s*$",
        RegexOptions.Compiled);
    private static readonly Regex ValPairRegex = new(
        @"(?<key>-?\d+)\s+""(?<text>(?:[^""\\]|\\.)*)""",
        RegexOptions.Compiled);
    private static readonly Regex CycleTimeAttrRegex = new(
        @"^\s*BA_\s+""GenMsgCycleTime""\s+BO_\s+(?<id>\d+)\s+(?<val>\d+)\s*;",
        RegexOptions.Compiled);
    private static readonly Regex CommentMsgRegex = new(
        @"^CM_\s+BO_\s+(?<id>\d+)\s+""(?<text>(?:[^""\\]|\\.)*)""\s*;\s*$",
        RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex CommentSigRegex = new(
        @"^CM_\s+SG_\s+(?<id>\d+)\s+(?<sig>[A-Za-z0-9_]+)\s+""(?<text>(?:[^""\\]|\\.)*)""\s*;\s*$",
        RegexOptions.Compiled | RegexOptions.Singleline);

    static DbcService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static DbcDatabase LoadFile(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"找不到 DBC 文件：{path}", path);

        var bytes = File.ReadAllBytes(path);
        var content = DecodeText(bytes);
        var db = Parse(content, Path.GetFileName(path));
        db.FilePath = path;
        return db;
    }

    public static DbcDatabase Parse(string content, string fileName = "untitled.dbc")
    {
        var db = new DbcDatabase { FileName = fileName };
        var messageByRawId = new Dictionary<uint, DbcMessage>();
        DbcMessage? currentMessage = null;

        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal)
                           .Replace('\r', '\n')
                           .Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line)) continue;
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("VERSION", StringComparison.Ordinal))
            {
                var vm = VersionRegex.Match(line);
                if (vm.Success) db.Version = vm.Groups["ver"].Value;
                continue;
            }

            if (trimmed.StartsWith("BU_:", StringComparison.Ordinal) || trimmed.StartsWith("BU_ ", StringComparison.Ordinal))
            {
                var nm = NodesRegex.Match(line);
                if (nm.Success)
                {
                    foreach (var node in nm.Groups["nodes"].Value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                        db.Nodes.Add(node);
                }
                continue;
            }

            if (trimmed.StartsWith("BO_ ", StringComparison.Ordinal))
            {
                var mm = MessageRegex.Match(line);
                if (mm.Success &&
                    uint.TryParse(mm.Groups["id"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawId) &&
                    int.TryParse(mm.Groups["dlc"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dlc))
                {
                    var isExtended = (rawId & ExtendedIdFlag) != 0;
                    var canId = rawId & ~ExtendedIdFlag;
                    currentMessage = new DbcMessage
                    {
                        Id = canId,
                        Extended = isExtended,
                        Name = mm.Groups["name"].Value,
                        Dlc = Math.Clamp(dlc, 0, 8),
                        Transmitter = mm.Groups["tx"].Value
                    };
                    db.Messages.Add(currentMessage);
                    messageByRawId[rawId] = currentMessage;
                }
                else
                {
                    currentMessage = null;
                }
                continue;
            }

            if (trimmed.StartsWith("SG_ ", StringComparison.Ordinal) && currentMessage is not null)
            {
                var sm = SignalRegex.Match(line);
                if (!sm.Success) continue;

                var startBit = ParseInt(sm.Groups["start"].Value);
                var length = ParseInt(sm.Groups["len"].Value);
                if (length is <= 0 or > 64) continue;

                var muxText = sm.Groups["mux"].Value;
                var signal = new DbcSignal
                {
                    Name = sm.Groups["name"].Value,
                    StartBit = startBit,
                    Length = length,
                    IsLittleEndian = sm.Groups["order"].Value == "1",
                    IsSigned = sm.Groups["sign"].Value == "-",
                    Factor = ParseDouble(sm.Groups["factor"].Value, 1.0),
                    Offset = ParseDouble(sm.Groups["offset"].Value, 0.0),
                    Minimum = ParseDouble(sm.Groups["min"].Value, 0.0),
                    Maximum = ParseDouble(sm.Groups["max"].Value, 0.0),
                    Unit = sm.Groups["unit"].Value,
                    IsMultiplexer = muxText == "M",
                    MultiplexValue = muxText.Length > 1 && muxText[0] == 'm' &&
                                     long.TryParse(muxText[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mv)
                        ? mv
                        : null
                };

                var rxText = sm.Groups["rx"].Value;
                foreach (var rx in rxText.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                    signal.Receivers.Add(rx);

                currentMessage.Signals.Add(signal);
                continue;
            }

            if (trimmed.StartsWith("SIG_VALTYPE_ ", StringComparison.Ordinal))
            {
                var tm = SigValTypeRegex.Match(line);
                if (tm.Success &&
                    uint.TryParse(tm.Groups["id"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawId) &&
                    messageByRawId.TryGetValue(rawId, out var msg))
                {
                    var sig = msg.Signals.FirstOrDefault(s => s.Name == tm.Groups["sig"].Value);
                    if (sig is not null)
                    {
                        var valType = tm.Groups["type"].Value;
                        if (valType == "1") sig.IsFloat = true;
                        else if (valType == "2") sig.IsDouble = true;
                    }
                }
                continue;
            }

            if (trimmed.StartsWith("VAL_ ", StringComparison.Ordinal))
            {
                var fullLine = CollectUntilSemicolon(lines, ref i);
                var valMatch = ValRegex.Match(fullLine);
                if (valMatch.Success &&
                    uint.TryParse(valMatch.Groups["id"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawId) &&
                    messageByRawId.TryGetValue(rawId, out var msg))
                {
                    var sig = msg.Signals.FirstOrDefault(s => s.Name == valMatch.Groups["sig"].Value);
                    if (sig is not null)
                    {
                        foreach (Match pm in ValPairRegex.Matches(valMatch.Groups["pairs"].Value))
                        {
                            if (long.TryParse(pm.Groups["key"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var key))
                                sig.ValueTable[key] = UnescapeDbcString(pm.Groups["text"].Value);
                        }
                    }
                }
                continue;
            }

            if (trimmed.StartsWith("BA_ ", StringComparison.Ordinal))
            {
                var cm = CycleTimeAttrRegex.Match(line);
                if (cm.Success &&
                    uint.TryParse(cm.Groups["id"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawId) &&
                    int.TryParse(cm.Groups["val"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cycleMs) &&
                    messageByRawId.TryGetValue(rawId, out var msg))
                {
                    msg.CycleTimeMs = cycleMs;
                }
                continue;
            }

            if (trimmed.StartsWith("CM_ ", StringComparison.Ordinal))
            {
                var fullComment = CollectUntilSemicolon(lines, ref i).TrimStart();
                var msgComment = CommentMsgRegex.Match(fullComment);
                if (msgComment.Success &&
                    uint.TryParse(msgComment.Groups["id"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawMsgId) &&
                    messageByRawId.TryGetValue(rawMsgId, out var msg))
                {
                    msg.Comment = UnescapeDbcString(msgComment.Groups["text"].Value);
                    continue;
                }
                var sigComment = CommentSigRegex.Match(fullComment);
                if (sigComment.Success &&
                    uint.TryParse(sigComment.Groups["id"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawSigMsgId) &&
                    messageByRawId.TryGetValue(rawSigMsgId, out var sigMsg))
                {
                    var sig = sigMsg.Signals.FirstOrDefault(s => s.Name == sigComment.Groups["sig"].Value);
                    if (sig is not null)
                        sig.Comment = UnescapeDbcString(sigComment.Groups["text"].Value);
                }
            }
        }

        db.Messages.Sort((a, b) =>
        {
            var extCmp = a.Extended.CompareTo(b.Extended);
            return extCmp != 0 ? extCmp : a.Id.CompareTo(b.Id);
        });
        db.RebuildIndex();
        return db;
    }

    public static DbcDecodedMessage? DecodeFrame(DbcDatabase db, CanFrame frame)
    {
        if (frame.Remote) return null;
        var message = db.FindMessage(frame.Id, frame.Extended);
        if (message is null) return null;

        var decoded = DecodeMessageData(message, frame.Data);
        var summary = decoded.Count == 0
            ? message.Name
            : $"{message.Name}: {string.Join(" | ", decoded.Select(s => $"{s.Signal.Name}={s.ValueText}"))}";
        return new DbcDecodedMessage(message, decoded, summary);
    }

    public static List<DbcDecodedSignal> DecodeMessageData(DbcMessage message, ReadOnlySpan<byte> data)
    {
        long? activeMuxValue = null;
        var muxSignal = message.Signals.FirstOrDefault(s => s.IsMultiplexer);
        if (muxSignal is not null)
        {
            if (TryExtractRawBits(data, muxSignal.StartBit, muxSignal.Length, muxSignal.IsLittleEndian, out var muxRaw))
            {
                activeMuxValue = muxSignal.IsSigned
                    ? SignExtend(muxRaw, muxSignal.Length)
                    : unchecked((long)muxRaw);
            }
        }

        var result = new List<DbcDecodedSignal>(message.Signals.Count);
        foreach (var signal in message.Signals)
        {
            if (signal.MultiplexValue.HasValue && activeMuxValue != signal.MultiplexValue.Value)
                continue;

            if (!TryDecodeSignal(signal, data, out var rawVal, out var physVal))
                continue;

            var valueText = FormatSignalValue(signal, rawVal, physVal);
            result.Add(new DbcDecodedSignal(signal, rawVal, physVal, valueText, $"{signal.Name} = {valueText}"));
        }
        return result;
    }

    public static bool TryDecodeSignal(DbcSignal signal, ReadOnlySpan<byte> data, out double rawValue, out double physicalValue)
    {
        rawValue = 0;
        physicalValue = 0;
        if (!TryExtractRawBits(data, signal.StartBit, signal.Length, signal.IsLittleEndian, out var rawBits))
            return false;

        if (signal.IsDouble && signal.Length == 64)
        {
            rawValue = BitConverter.UInt64BitsToDouble(rawBits);
        }
        else if (signal.IsFloat && signal.Length == 32)
        {
            rawValue = BitConverter.UInt32BitsToSingle(unchecked((uint)rawBits));
        }
        else if (signal.IsSigned)
        {
            rawValue = SignExtend(rawBits, signal.Length);
        }
        else
        {
            rawValue = rawBits;
        }

        physicalValue = rawValue * signal.Factor + signal.Offset;
        return double.IsFinite(physicalValue);
    }

    public static byte[] EncodeMessage(DbcMessage message, IReadOnlyDictionary<string, double> physicalValues, byte[]? baseData = null)
    {
        var length = Math.Clamp(message.Dlc, 0, 8);
        var buffer = new byte[length];
        if (baseData is not null)
            Array.Copy(baseData, buffer, Math.Min(baseData.Length, buffer.Length));

        long? activeMuxValue = null;
        var muxSignal = message.Signals.FirstOrDefault(s => s.IsMultiplexer);
        if (muxSignal is not null && physicalValues.TryGetValue(muxSignal.Name, out var muxPhys))
        {
            EncodeSignal(muxSignal, muxPhys, buffer);
            var muxRaw = Math.Abs(muxSignal.Factor) > 0 ? (muxPhys - muxSignal.Offset) / muxSignal.Factor : 0;
            activeMuxValue = (long)Math.Round(muxRaw);
        }

        foreach (var signal in message.Signals)
        {
            if (signal.IsMultiplexer) continue;
            if (signal.MultiplexValue.HasValue && activeMuxValue.HasValue && signal.MultiplexValue.Value != activeMuxValue.Value)
                continue;
            if (!physicalValues.TryGetValue(signal.Name, out var physical))
                continue;

            EncodeSignal(signal, physical, buffer);
        }

        return buffer;
    }

    public static void EncodeSignal(DbcSignal signal, double physicalValue, Span<byte> data)
    {
        var factor = Math.Abs(signal.Factor) > 0 ? signal.Factor : 1.0;
        var rawDouble = (physicalValue - signal.Offset) / factor;

        ulong rawBits;
        if (signal.IsDouble && signal.Length == 64)
        {
            rawBits = BitConverter.DoubleToUInt64Bits(rawDouble);
        }
        else if (signal.IsFloat && signal.Length == 32)
        {
            rawBits = BitConverter.SingleToUInt32Bits((float)rawDouble);
        }
        else if (signal.IsSigned)
        {
            var signedVal = (long)Math.Round(rawDouble);
            var min = signal.Length == 64 ? long.MinValue : -(1L << (signal.Length - 1));
            var max = signal.Length == 64 ? long.MaxValue : (1L << (signal.Length - 1)) - 1;
            signedVal = Math.Clamp(signedVal, min, max);
            var mask = signal.Length == 64 ? ulong.MaxValue : (1UL << signal.Length) - 1;
            rawBits = unchecked((ulong)signedVal) & mask;
        }
        else
        {
            var max = signal.Length == 64 ? ulong.MaxValue : (1UL << signal.Length) - 1;
            var rounded = Math.Round(rawDouble);
            rawBits = rounded <= 0 ? 0 : rounded >= max ? max : (ulong)rounded;
        }

        InsertRawBits(data, signal.StartBit, signal.Length, signal.IsLittleEndian, rawBits);
    }

    public static bool TryExtractRawBits(ReadOnlySpan<byte> data, int startBit, int length, bool isLittleEndian, out ulong result)
    {
        result = 0;
        if (length is <= 0 or > 64 || startBit < 0) return false;
        var totalBits = data.Length * 8;

        if (isLittleEndian)
        {
            if (startBit + length > totalBits) return false;
            for (var i = 0; i < length; i++)
            {
                var bitPos = startBit + i;
                var byteIdx = bitPos >> 3;
                var bitInByte = bitPos & 7;
                if (((data[byteIdx] >> bitInByte) & 1) != 0)
                    result |= 1UL << i;
            }
            return true;
        }

        // Motorola (Big Endian / DBC sawtooth numbering): startBit is the MSB position.
        var curBit = startBit;
        for (var i = 0; i < length; i++)
        {
            if (curBit < 0 || curBit >= totalBits) return false;
            var byteIdx = curBit >> 3;
            var bitInByte = curBit & 7;
            var bit = (uint)((data[byteIdx] >> bitInByte) & 1);
            result = (result << 1) | bit;
            curBit = (curBit & 7) == 0 ? curBit + 15 : curBit - 1;
        }
        return true;
    }

    public static void InsertRawBits(Span<byte> data, int startBit, int length, bool isLittleEndian, ulong rawBits)
    {
        if (length is <= 0 or > 64 || startBit < 0) return;
        var totalBits = data.Length * 8;

        if (isLittleEndian)
        {
            for (var i = 0; i < length; i++)
            {
                var bitPos = startBit + i;
                if (bitPos >= totalBits) break;
                var byteIdx = bitPos >> 3;
                var bitMask = (byte)(1 << (bitPos & 7));
                if (((rawBits >> i) & 1UL) != 0) data[byteIdx] |= bitMask;
                else data[byteIdx] &= (byte)~bitMask;
            }
            return;
        }

        var curBit = startBit;
        for (var i = 0; i < length; i++)
        {
            if (curBit < 0 || curBit >= totalBits) break;
            var byteIdx = curBit >> 3;
            var bitMask = (byte)(1 << (curBit & 7));
            var srcBit = (rawBits >> (length - 1 - i)) & 1UL;
            if (srcBit != 0) data[byteIdx] |= bitMask;
            else data[byteIdx] &= (byte)~bitMask;
            curBit = (curBit & 7) == 0 ? curBit + 15 : curBit - 1;
        }
    }

    public static string FormatSignalValue(DbcSignal signal, double rawValue, double physicalValue)
    {
        if (!signal.IsFloat && !signal.IsDouble && signal.ValueTable.Count > 0)
        {
            var rawKey = (long)Math.Round(rawValue);
            if (signal.ValueTable.TryGetValue(rawKey, out var label))
                return $"{label} ({rawKey})";
        }

        var numText = CurveParserService.FormatValue(physicalValue, signal.IsFloat || signal.IsDouble);
        return string.IsNullOrWhiteSpace(signal.Unit) ? numText : $"{numText} {signal.Unit}";
    }

    private static long SignExtend(ulong value, int bitLength)
    {
        if (bitLength >= 64) return unchecked((long)value);
        var signBit = 1UL << (bitLength - 1);
        if ((value & signBit) == 0) return unchecked((long)value);
        var mask = ~((1UL << bitLength) - 1);
        return unchecked((long)(value | mask));
    }

    private static string CollectUntilSemicolon(string[] lines, ref int index)
    {
        var current = lines[index];
        if (EndsWithUnquotedSemicolon(current)) return current;

        var sb = new StringBuilder(current);
        while (index + 1 < lines.Length)
        {
            index++;
            sb.Append('\n').Append(lines[index]);
            if (EndsWithUnquotedSemicolon(lines[index])) break;
        }
        return sb.ToString();
    }

    private static bool EndsWithUnquotedSemicolon(string line)
    {
        var trimmed = line.TrimEnd();
        return trimmed.EndsWith(';');
    }

    private static string UnescapeDbcString(string value) =>
        value.Replace("\\\"", "\"", StringComparison.Ordinal)
             .Replace("\\\\", "\\", StringComparison.Ordinal)
             .Replace("\\n", "\n", StringComparison.Ordinal)
             .Replace("\\r", "\r", StringComparison.Ordinal);

    private static int ParseInt(string text) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    private static double ParseDouble(string text, double fallback) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : fallback;

    private static string DecodeText(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        try
        {
            var utf8Strict = new UTF8Encoding(false, true);
            return utf8Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(54936).GetString(bytes); // GB18030
        }
    }
}
