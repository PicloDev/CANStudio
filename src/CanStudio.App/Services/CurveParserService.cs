using System.Buffers.Binary;
using System.Globalization;
using CanStudio.Models;

namespace CanStudio.Services;

public static class CurveParserService
{
    public static readonly string[] DataTypeOptions = ["无符号整型", "有符号整型", "浮点型"];
    public static readonly string[] ByteOrderOptions = ["小端", "大端"];

    public static bool TryCompile(
        string idHex,
        string byteRange,
        string dataType,
        string byteOrder,
        out CurveCompiledRule rule,
        out string error,
        string? byteFilter = null,
        double scale = 1.0)
    {
        rule = default;
        error = string.Empty;

        var idText = (idHex ?? string.Empty).Trim();
        if (idText.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            idText = idText[2..];
        if (idText.Length == 0 || !uint.TryParse(idText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id))
        {
            error = "帧 ID 不是有效的十六进制数。";
            return false;
        }
        if (id > 0x1FFFFFFFu)
        {
            error = "帧 ID 超出 29 位 CAN ID 范围。";
            return false;
        }

        if (!TryParseByteRange(byteRange, out var startByte, out var endByte, out error))
            return false;

        var count = endByte - startByte + 1;
        var isFloat = string.Equals(dataType, "浮点型", StringComparison.OrdinalIgnoreCase);
        var isSigned = string.Equals(dataType, "有符号整型", StringComparison.OrdinalIgnoreCase);
        var isLittleEndian = !string.Equals(byteOrder, "大端", StringComparison.OrdinalIgnoreCase);

        if (isFloat)
        {
            if (count is not (4 or 8))
            {
                error = "浮点型字段范围必须为 4 字节（如 0-3）或 8 字节（0-7）。";
                return false;
            }
        }
        else if (count is < 1 or > 8)
        {
            error = "整型字段范围必须在 1 到 8 字节之间。";
            return false;
        }

        if (!TryParseByteFilter(byteFilter, out var filterMask, out var filterValues, out error))
            return false;

        if (!double.IsFinite(scale))
        {
            error = "缩放倍数必须是有效数值。";
            return false;
        }

        rule = new CurveCompiledRule(id, startByte, endByte, isSigned, isFloat, isLittleEndian, filterMask, filterValues, scale);
        return true;
    }

    public static bool TryParseByteFilter(string? filterText, out byte mask, out ulong values, out string error)
    {
        mask = 0;
        values = 0;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(filterText)) return true;

        var tokens = filterText.Split([' ', ',', ';', '|'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > 8)
        {
            error = "字节筛选最多支持 8 个字节。";
            return false;
        }
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i].Trim();
            if (token is "*" or "-" or "?" or "**" or "--" or "??") continue;
            if (token.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) token = token[2..];
            if (!byte.TryParse(token, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                error = $"第 {i} 字节筛选值 “{tokens[i]}” 不是有效的十六进制字节（00~FF）。";
                return false;
            }
            mask |= (byte)(1 << i);
            values |= (ulong)b << (i * 8);
        }
        return true;
    }

    public static bool TryParseByteRange(string? text, out int startByte, out int endByte, out string error)
    {
        startByte = 0;
        endByte = 0;
        error = string.Empty;

        var raw = (text ?? string.Empty).Trim();
        if (raw.Length == 0)
        {
            error = "请填写字节范围（如 0 或 2-3）。";
            return false;
        }

        raw = raw.Replace("..", "-", StringComparison.Ordinal)
                 .Replace(":", "-", StringComparison.Ordinal)
                 .Replace("~", "-", StringComparison.Ordinal)
                 .Replace(" ", string.Empty, StringComparison.Ordinal);

        var parts = raw.Split('-', StringSplitOptions.None);
        if (parts.Length == 1)
        {
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out startByte))
            {
                error = "字节范围格式无效，请使用 0 或 2-3。";
                return false;
            }
            endByte = startByte;
        }
        else if (parts.Length == 2)
        {
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out startByte) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out endByte))
            {
                error = "字节范围格式无效，请使用 0 或 2-3。";
                return false;
            }
        }
        else
        {
            error = "字节范围格式无效，请使用 0 或 2-3。";
            return false;
        }

        if (startByte is < 0 or > 7 || endByte is < 0 or > 7)
        {
            error = "经典 CAN 字节索引范围为 0 到 7。";
            return false;
        }
        if (endByte < startByte)
        {
            error = "结束字节不能小于起始字节。";
            return false;
        }

        return true;
    }

    public static bool TryDecode(in CurveCompiledRule rule, CanFrame frame, out double value)
    {
        value = 0;
        if (frame.Remote || frame.Id != rule.Id) return false;
        var data = frame.Data;
        if (rule.FilterMask != 0)
        {
            for (var i = 0; i < 8; i++)
            {
                if ((rule.FilterMask & (1 << i)) == 0) continue;
                var expected = (byte)((rule.FilterValues >> (i * 8)) & 0xFF);
                if (data.Length <= i || data[i] != expected) return false;
            }
        }
        if (data.Length <= rule.EndByte) return false;

        var slice = data.AsSpan(rule.StartByte, rule.ByteCount);
        if (rule.IsFloat)
        {
            if (slice.Length == 4)
            {
                var f = rule.IsLittleEndian
                    ? BinaryPrimitives.ReadSingleLittleEndian(slice)
                    : BinaryPrimitives.ReadSingleBigEndian(slice);
                if (!float.IsFinite(f)) return false;
                value = f * rule.Scale;
                return true;
            }
            if (slice.Length == 8)
            {
                var d = rule.IsLittleEndian
                    ? BinaryPrimitives.ReadDoubleLittleEndian(slice)
                    : BinaryPrimitives.ReadDoubleBigEndian(slice);
                if (!double.IsFinite(d)) return false;
                value = d * rule.Scale;
                return true;
            }
            return false;
        }

        ulong unsignedValue = 0;
        if (rule.IsLittleEndian)
        {
            for (var i = slice.Length - 1; i >= 0; i--)
                unsignedValue = (unsignedValue << 8) | slice[i];
        }
        else
        {
            for (var i = 0; i < slice.Length; i++)
                unsignedValue = (unsignedValue << 8) | slice[i];
        }

        if (rule.IsSigned)
        {
            var bitWidth = slice.Length * 8;
            if (bitWidth == 64)
            {
                value = unchecked((long)unsignedValue) * rule.Scale;
                return true;
            }
            var signBit = 1UL << (bitWidth - 1);
            if ((unsignedValue & signBit) != 0)
            {
                var mask = ~((1UL << bitWidth) - 1);
                value = unchecked((long)(unsignedValue | mask)) * rule.Scale;
            }
            else
            {
                value = unsignedValue * rule.Scale;
            }
            return true;
        }

        value = unsignedValue * rule.Scale;
        return true;
    }

    public static string FormatValue(double value, bool isFloat)
    {
        if (!double.IsFinite(value)) return "NaN";
        if (Math.Abs(value - Math.Truncate(value)) < 1e-9 && Math.Abs(value) < 9e15)
            return ((long)Math.Round(value)).ToString(CultureInfo.InvariantCulture);
        if (Math.Abs(value) < 1e12 && Math.Abs(value) >= 1e-6)
            return value.ToString("0.######", CultureInfo.InvariantCulture);
        return value.ToString("G6", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 与 JLinkWatch curve_points 一致：保留首点、末点以及每个分桶的首/末/极小/极大点。
    /// </summary>
    public static (double[] X, double[] Y) Downsample(
        IReadOnlyList<double> times,
        IReadOnlyList<double> values,
        int startIndex,
        int count,
        int limit)
    {
        if (count <= 0) return ([], []);
        if (count <= limit || limit <= 8)
        {
            var outX = new double[count];
            var outY = new double[count];
            for (var i = 0; i < count; i++)
            {
                outX[i] = times[startIndex + i];
                outY[i] = values[startIndex + i];
            }
            return (outX, outY);
        }

        var buckets = Math.Max(1, (limit - 4) / 4);
        var width = (count + buckets - 1) / buckets;
        var fullBuckets = count / width;
        var indices = new List<int>(Math.Min(count, fullBuckets * 4 + 4))
        {
            startIndex,
            startIndex + count - 1
        };

        for (var b = 0; b < fullBuckets; b++)
        {
            var bStart = startIndex + b * width;
            var bEnd = bStart + width - 1;
            var minIdx = bStart;
            var maxIdx = bStart;
            var minVal = values[bStart];
            var maxVal = minVal;
            for (var i = bStart + 1; i <= bEnd; i++)
            {
                var v = values[i];
                if (v < minVal) { minVal = v; minIdx = i; }
                if (v > maxVal) { maxVal = v; maxIdx = i; }
            }
            indices.Add(bStart);
            indices.Add(minIdx);
            indices.Add(maxIdx);
            indices.Add(bEnd);
        }

        var tailStart = startIndex + fullBuckets * width;
        if (tailStart < startIndex + count)
        {
            var minIdx = tailStart;
            var maxIdx = tailStart;
            var minVal = values[tailStart];
            var maxVal = minVal;
            for (var i = tailStart + 1; i < startIndex + count; i++)
            {
                var v = values[i];
                if (v < minVal) { minVal = v; minIdx = i; }
                if (v > maxVal) { maxVal = v; maxIdx = i; }
            }
            indices.Add(minIdx);
            indices.Add(maxIdx);
        }

        indices.Sort();
        var uniqueCount = 0;
        var prev = -1;
        for (var i = 0; i < indices.Count; i++)
        {
            if (indices[i] != prev)
            {
                indices[uniqueCount++] = indices[i];
                prev = indices[i];
            }
        }

        var resultX = new double[uniqueCount];
        var resultY = new double[uniqueCount];
        for (var i = 0; i < uniqueCount; i++)
        {
            var idx = indices[i];
            resultX[i] = times[idx];
            resultY[i] = values[idx];
        }
        return (resultX, resultY);
    }

    public static int LowerBound(IReadOnlyList<double> sorted, double target)
    {
        var lo = 0;
        var hi = sorted.Count;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (sorted[mid] < target) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    public static int UpperBound(IReadOnlyList<double> sorted, double target)
    {
        var lo = 0;
        var hi = sorted.Count;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (sorted[mid] <= target) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
