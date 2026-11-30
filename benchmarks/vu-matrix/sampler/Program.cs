using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
for (var i = 0; i < args.Length - 1; i += 2)
    options[args[i].TrimStart('-')] = args[i + 1];

var specPath = options.GetValueOrDefault("spec") ?? throw new ArgumentException("--spec is required");
var outputPath = options.GetValueOrDefault("output") ?? throw new ArgumentException("--output is required");
var durationSeconds = double.Parse(options.GetValueOrDefault("duration-seconds") ?? "60");
var intervalMs = int.Parse(options.GetValueOrDefault("interval-ms") ?? "500");

using var spec = JsonDocument.Parse(File.ReadAllText(specPath));
var groups = spec.RootElement.GetProperty("groups")
    .EnumerateArray()
    .Select(group => new
    {
        Role = group.GetProperty("role").GetString() ?? "",
        Pids = group.GetProperty("pids").EnumerateArray().Select(p => p.GetInt32()).Where(p => p > 0).ToArray()
    })
    .Where(group => group.Pids.Length > 0)
    .ToArray();

var logical = Environment.ProcessorCount;
var startedAt = DateTime.UtcNow;
var state = new Dictionary<int, ProcessState>();
var rows = new List<SampleRow>();

foreach (var group in groups)
foreach (var pid in group.Pids)
{
    try
    {
        var process = Process.GetProcessById(pid);
        var cpu = process.TotalProcessorTime.TotalMilliseconds;
        state[pid] = new ProcessState(group.Role, cpu, cpu, DateTime.UtcNow);
    }
    catch (ArgumentException) { }
}

var deadline = DateTime.UtcNow.AddSeconds(durationSeconds);
while (DateTime.UtcNow < deadline)
{
    var now = DateTime.UtcNow;
    foreach (var group in groups)
    foreach (var pid in group.Pids)
    {
        if (!state.TryGetValue(pid, out var tracked))
            continue;

        try
        {
            var process = Process.GetProcessById(pid);
            var cpuMs = process.TotalProcessorTime.TotalMilliseconds;
            var elapsed = (now - tracked.LastAt).TotalMilliseconds;
            var cpuPct = elapsed > 0 ? Math.Round((cpuMs - tracked.LastCpuMs) / elapsed * 100, 2) : (double?)null;
            tracked.LastCpuMs = cpuMs;
            tracked.LastAt = now;

            rows.Add(new SampleRow(
                now.ToString("o"),
                pid,
                tracked.Role,
                Math.Round(process.WorkingSet64 / 1048576d, 2),
                Math.Round(process.PrivateMemorySize64 / 1048576d, 2),
                cpuPct,
                process.Threads.Count,
                process.HandleCount));
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
    }

    Thread.Sleep(intervalMs);
}

var result = new
{
    intervalMs,
    durationSeconds,
    logicalProcessors = logical,
    startedAt = startedAt.ToString("o"),
    finishedAt = DateTime.UtcNow.ToString("o"),
    groups = groups.Select(group => new { role = group.Role, pids = group.Pids, processes = Array.Empty<object>() }),
    rows
};

Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
File.WriteAllText(outputPath, JsonSerializer.Serialize(result, new JsonSerializerOptions
{
    WriteIndented = false,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
}));

internal sealed class ProcessState(string role, double firstCpuMs, double lastCpuMs, DateTime lastAt)
{
    public string Role { get; } = role;
    public double FirstCpuMs { get; } = firstCpuMs;
    public double LastCpuMs { get; set; } = lastCpuMs;
    public DateTime LastAt { get; set; } = lastAt;
}

internal sealed record SampleRow(
    string at,
    int pid,
    string role,
    double workingSetMb,
    double privateMb,
    double? cpuPctOneCore,
    int threads,
    int handles);
