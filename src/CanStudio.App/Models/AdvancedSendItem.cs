namespace CanStudio.Models;

public sealed class AdvancedSendItem
{
    public int Sequence { get; set; }
    public bool Enabled { get; set; } = true;
    public string FrameFormat { get; set; } = "标准帧";
    public string FrameType { get; set; } = "数据帧";
    public string Id { get; set; } = "123";
    public string Data { get; set; } = "00 01 02 03 04 05 06 07";
    public string Note { get; set; } = string.Empty;
}
