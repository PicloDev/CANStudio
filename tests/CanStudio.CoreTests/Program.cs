using CanStudio.Models;
using CanStudio.Services;

var output = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "test-output", "advanced-list-roundtrip.txt"));
Directory.CreateDirectory(Path.GetDirectoryName(output)!);

var expected = new[]
{
    new AdvancedSendItem { Enabled = true, FrameFormat = "标准帧", FrameType = "数据帧", Id = "603", Data = "40 00 61 00 00 00 00 00", Note = "点火状态" },
    new AdvancedSendItem { Enabled = false, FrameFormat = "扩展帧", FrameType = "远程帧", Id = "0CFF2711", Data = "", Note = "查询帧" }
};

await AdvancedListTextService.SaveAsync(output, expected);
var actual = await AdvancedListTextService.LoadAsync(output);

if (actual.Count != expected.Length || actual[0].Id != "603" || actual[0].Data != expected[0].Data || actual[0].Note != "点火状态" || actual[1].FrameFormat != "扩展帧" || actual[1].FrameType != "远程帧" || actual[1].Note != "查询帧")
    throw new InvalidOperationException("高级发送列表 TXT 往返测试失败。");

Console.WriteLine($"PASS: TXT 列表导入导出往返成功，共 {actual.Count} 条。文件：{output}");
