using System.Globalization;
using System.IO;
using System.Text;
using CanStudio.Models;

namespace CanStudio.Services;

public static class CsvLogService
{
    public static async Task SaveAsync(string path, IEnumerable<CanFrame> frames, CancellationToken cancellationToken = default)
    {
        await using var writer = new StreamWriter(path, false, new UTF8Encoding(true), 65_536);
        await writer.WriteLineAsync("Sequence,Timestamp,Direction,ID,Format,Type,Length,Data");
        var line = new StringBuilder(128);
        foreach (var frame in frames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            line.Clear();
            line.Append(frame.Sequence.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(frame.Timestamp.ToString("O", CultureInfo.InvariantCulture)).Append(',')
                .Append(frame.Direction).Append(',')
                .Append(frame.IdText).Append(',')
                .Append(frame.Extended ? "Extended" : "Standard").Append(',')
                .Append(frame.Remote ? "Remote" : "Data").Append(',')
                .Append(frame.DataLength.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append('"').Append(frame.DataText).Append('"');
            await writer.WriteLineAsync(line, cancellationToken);
        }
    }
}
