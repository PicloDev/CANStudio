using System.IO;
using System.Text;
using CanStudio.Models;

namespace CanStudio.Services;

public static class AdvancedListTextService
{
    public static async Task SaveAsync(string path, IEnumerable<AdvancedSendItem> items, CancellationToken cancellationToken = default)
    {
        await using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        await writer.WriteLineAsync(FormatTableRow("序号", "启用", "帧格式", "帧类型", "帧ID", "数据(HEX)", "备注"));
        var fallbackSequence = 1;
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await writer.WriteLineAsync(FormatTableRow(
                (item.Sequence > 0 ? item.Sequence : fallbackSequence).ToString(),
                item.Enabled ? "1" : "0",
                item.FrameFormat,
                item.FrameType,
                item.Id,
                item.Data,
                item.Note.Replace('\t', ' ').Replace('|', ' ')));
            fallbackSequence++;
        }
    }

    public static async Task<IReadOnlyList<AdvancedSendItem>> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        var lines = await File.ReadAllLinesAsync(path, cancellationToken);
        if (lines.Length == 0) return [];

        var first = SplitLine(lines[0]);
        var hasHeader = first.Any(value => value.Contains("ID", StringComparison.OrdinalIgnoreCase) || value.Contains("帧", StringComparison.Ordinal));
        var header = hasHeader ? first.Select(NormalizeHeader).ToArray() : Array.Empty<string>();
        var result = new List<AdvancedSendItem>();

        for (var lineIndex = hasHeader ? 1 : 0; lineIndex < lines.Length; lineIndex++)
        {
            if (string.IsNullOrWhiteSpace(lines[lineIndex])) continue;
            var values = SplitLine(lines[lineIndex]);
            string Get(string name, int fallback)
            {
                if (header.Length > 0)
                {
                    var index = Array.IndexOf(header, name);
                    if (index >= 0 && index < values.Count) return values[index].Trim();
                }
                return fallback < values.Count ? values[fallback].Trim() : string.Empty;
            }

            var enabledText = Get("enabled", 0);
            var id = Get("id", 3).Replace("0x", "", StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(id)) continue;
            result.Add(new AdvancedSendItem
            {
                Enabled = enabledText is not ("0" or "false" or "False" or "否"),
                FrameFormat = NormalizeFormat(Get("format", 1)),
                FrameType = NormalizeType(Get("type", 2)),
                Id = id.ToUpperInvariant(),
                Data = NormalizeData(Get("data", 4)),
                Note = Get("note", 5)
            });
        }
        return result;
    }

    private static string NormalizeHeader(string value)
    {
        var text = value.Trim().Replace(" ", string.Empty).ToLowerInvariant();
        if (text.Contains("enable") || text.Contains("启用") || text.Contains("选择")) return "enabled";
        if (text.Contains("format") || text.Contains("帧格式")) return "format";
        if (text.Contains("type") || text.Contains("帧类型")) return "type";
        if (text is "id" or "帧id" || text.Contains("帧id")) return "id";
        if (text.Contains("data") || text.Contains("数据")) return "data";
        if (text.Contains("note") || text.Contains("remark") || text.Contains("备注")) return "note";
        return text;
    }

    private static string NormalizeFormat(string value) =>
        value.Contains("扩展", StringComparison.OrdinalIgnoreCase) || value.Contains("extended", StringComparison.OrdinalIgnoreCase) ? "扩展帧" : "标准帧";

    private static string NormalizeType(string value) =>
        value.Contains("远程", StringComparison.OrdinalIgnoreCase) || value.Contains("remote", StringComparison.OrdinalIgnoreCase) ? "远程帧" : "数据帧";

    private static string NormalizeData(string value)
    {
        var parts = value.Split([' ', '-', ';', ':'], StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", parts.Select(part => part.Replace("0x", "", StringComparison.OrdinalIgnoreCase).PadLeft(2, '0').ToUpperInvariant()));
    }

    private static List<string> SplitLine(string line)
    {
        var delimiter = line.Contains('|') ? '|' : line.Contains('\t') ? '\t' : ',';
        return line.Split(delimiter).Select(value => value.Trim().Trim('"')).ToList();
    }

    private static string FormatTableRow(string sequence, string enabled, string format, string type, string id, string data, string note) =>
        string.Join(" | ",
            PadDisplay(sequence, 4),
            PadDisplay(enabled, 4),
            PadDisplay(format, 6),
            PadDisplay(type, 6),
            PadDisplay(id, 8),
            PadDisplay(data, 23),
            note);

    private static string PadDisplay(string value, int width)
    {
        var displayWidth = value.Sum(character => character <= 0x7F ? 1 : 2);
        return value + new string(' ', Math.Max(0, width - displayWidth));
    }
}
