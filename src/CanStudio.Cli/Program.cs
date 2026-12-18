using System.Net.Http.Json;
using System.Text.Json;

return await MainAsync(args);

static async Task<int> MainAsync(string[] args)
{
    if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
    {
        PrintHelp();
        return 0;
    }
    try
    {
        var endpoint = await LoadEndpointAsync();
        using var client = new HttpClient { BaseAddress = new Uri(endpoint.BaseUrl), Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.Add("X-CanStudio-Token", endpoint.Token);
        var command = args[0].ToLowerInvariant();
        return command switch
        {
            "status" => await GetAsync(client, "/api/status"),
            "devices" => await GetAsync(client, $"/api/devices?driver={Uri.EscapeDataString(GetOption(args, "--driver") ?? "Ginkgo")}"),
            "frames" => await GetAsync(client, $"/api/frames?count={GetOption(args, "--count") ?? "50"}"),
            "watch" => await WatchAsync(client),
            "connect" => await ConnectAsync(client, args),
            "start" => await PostAsync(client, "/api/start"),
            "stop" => await PostAsync(client, "/api/stop"),
            "disconnect" => await PostAsync(client, "/api/disconnect"),
            "clear" => await PostAsync(client, "/api/clear"),
            "export" => await ExportAsync(client, args),
            "send" => await SendAsync(client, args),
            _ => throw new ArgumentException($"未知命令：{args[0]}")
        };
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"错误：{ex.Message}");
        return 1;
    }
}

static async Task<int> ConnectAsync(HttpClient client, string[] args)
{
    var body = new
    {
        driver = GetOption(args, "--driver") ?? "Ginkgo",
        deviceIndex = ParseInt(GetOption(args, "--device") ?? "0"),
        channel = ParseInt(GetOption(args, "--channel") ?? "0"),
        bitrate = ParseInt(GetOption(args, "--bitrate") ?? "125000"),
        listenOnly = HasFlag(args, "--listen-only"),
        acceptanceCode = 0u,
        acceptanceMask = uint.MaxValue
    };
    return await PostJsonAsync(client, "/api/connect", body);
}

static async Task<int> ExportAsync(HttpClient client, string[] args)
{
    var path = GetOption(args, "--path") ?? throw new ArgumentException("export 需要 --path。");
    var count = ParseInt(GetOption(args, "--count") ?? "5000");
    return await PostJsonAsync(client, "/api/export", new { path, count });
}

static async Task<int> SendAsync(HttpClient client, string[] args)
{
    var idText = GetOption(args, "--id") ?? throw new ArgumentException("send 需要 --id。");
    var dataText = GetOption(args, "--data") ?? string.Empty;
    var body = new
    {
        id = ParseUInt(idText),
        data = ParseData(dataText),
        extended = HasFlag(args, "--extended"),
        remote = HasFlag(args, "--remote")
    };
    return await PostJsonAsync(client, "/api/send", body);
}

static async Task<int> WatchAsync(HttpClient client)
{
    using var response = await client.GetAsync("/api/frames/stream", HttpCompletionOption.ResponseHeadersRead);
    await EnsureSuccessAsync(response);
    await using var stream = await response.Content.ReadAsStreamAsync();
    using var reader = new StreamReader(stream);
    Console.WriteLine("已连接实时 CAN 数据流，按 Ctrl+C 结束。\n");
    while (await reader.ReadLineAsync() is { } line)
    {
        if (line.StartsWith("data: ", StringComparison.Ordinal)) Console.WriteLine(Pretty(line[6..]));
    }
    return 0;
}

static async Task<int> GetAsync(HttpClient client, string path)
{
    using var response = await client.GetAsync(path);
    await EnsureSuccessAsync(response);
    Console.WriteLine(Pretty(await response.Content.ReadAsStringAsync()));
    return 0;
}

static async Task<int> PostAsync(HttpClient client, string path) => await PostJsonAsync(client, path, new { });

static async Task<int> PostJsonAsync(HttpClient client, string path, object body)
{
    using var response = await client.PostAsJsonAsync(path, body);
    await EnsureSuccessAsync(response);
    Console.WriteLine(Pretty(await response.Content.ReadAsStringAsync()));
    return 0;
}

static async Task EnsureSuccessAsync(HttpResponseMessage response)
{
    if (response.IsSuccessStatusCode) return;
    throw new HttpRequestException($"HTTP {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
}

static async Task<Endpoint> LoadEndpointAsync()
{
    var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanStudio", "endpoint.json");
    if (!File.Exists(path)) throw new FileNotFoundException("CanStudio 未运行，找不到 AI 接口信息。", path);
    return JsonSerializer.Deserialize<Endpoint>(await File.ReadAllTextAsync(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
        ?? throw new InvalidDataException("AI 接口信息无效。");
}

static string? GetOption(string[] args, string name)
{
    var index = Array.FindIndex(args, value => value.Equals(name, StringComparison.OrdinalIgnoreCase));
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

static bool HasFlag(string[] args, string name) => args.Any(value => value.Equals(name, StringComparison.OrdinalIgnoreCase));
static int ParseInt(string value) => value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt32(value[2..], 16) : int.Parse(value);
static uint ParseUInt(string value) => value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToUInt32(value[2..], 16) : uint.Parse(value);
static byte[] ParseData(string text) => text.Split([' ', ',', '-'], StringSplitOptions.RemoveEmptyEntries).Select(value => Convert.ToByte(value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value, 16)).ToArray();
static string Pretty(string json) { using var doc = JsonDocument.Parse(json); return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }); }

static void PrintHelp()
{
    Console.WriteLine("""
CanStudio CLI — Codex/自动化控制入口

  canstudio-cli status
  canstudio-cli devices [--driver Ginkgo|Simulation]
  canstudio-cli connect [--driver Ginkgo|Simulation] [--device 0] [--channel 0] [--bitrate 500000]
  canstudio-cli start | stop | disconnect | clear
  canstudio-cli send --id 0x123 --data "01 02 03" [--extended] [--remote]
  canstudio-cli frames [--count 50]
  canstudio-cli watch
  canstudio-cli export --path "D:\\CAN-log.csv" [--count 5000]
""");
}

file sealed record Endpoint(string BaseUrl, string Token);
