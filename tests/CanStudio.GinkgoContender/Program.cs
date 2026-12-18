using CanStudio.Drivers;
using CanStudio.Models;

var driverPath = args.Length > 0 ? args[0] : throw new ArgumentException("需要 Ginkgo_Driver.dll 路径。");
Environment.SetEnvironmentVariable("GINKGO_DRIVER_PATH", driverPath);

await using var driver = new GinkgoDriver();
var devices = await driver.ScanAsync();
Console.WriteLine($"竞争进程扫描到 {devices.Count} 个 Ginkgo 设备。");
if (devices.Count == 0) return;

await driver.OpenAsync(new CanConnectionSettings("Ginkgo", 0, 0, 125_000));
Console.WriteLine("竞争进程已打开设备，准备关闭。");
await driver.CloseAsync();
Console.WriteLine("竞争进程已关闭设备。");
