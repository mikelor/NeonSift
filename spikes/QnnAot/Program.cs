// Spike #22 — QNN on the Hexagon NPU from C#, under the JIT and under Native AOT.
//
// Rechecks the findings recorded in the Atlas repository against current packages,
// then answers the questions Atlas left open for NeonSift:
//   - does the plugin provider work from a Native AOT executable?
//   - how are provider options (performance mode) set alongside device selection?
//   - what does context caching save?
//
// Run:  dotnet run -c Release            (JIT)
//       dotnet publish -c Release        (Native AOT), then run the exe
using System.Diagnostics;
using System.Runtime;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Qualcomm.ML.OnnxRuntime.QNN;

string modelPath = args.FirstOrDefault(a => !a.StartsWith("--"))
    ?? Path.Combine(AppContext.BaseDirectory, "assets", "qnn_probe.onnx");
string work = Path.Combine(Path.GetTempPath(), "neonsift-qnn-spike");
Directory.CreateDirectory(work);

bool aot = JitInfo.GetCompiledMethodCount() == 0;
Console.WriteLine($"mode           : {(aot ? "Native AOT" : "JIT")}");
Console.WriteLine($"ORT            : {OrtEnv.Instance().GetVersionString()}");
Console.WriteLine($"model          : {modelPath}");

// RID-specific builds put the natives beside the exe; portable ones under runtimes/.
string[] candidates =
[
    AppContext.BaseDirectory,
    Path.Combine(AppContext.BaseDirectory, "runtimes", "win-arm64", "native"),
];
string? nativeDir = candidates.FirstOrDefault(d => File.Exists(Path.Combine(d, "onnxruntime_providers_qnn.dll")));
Console.WriteLine($"native dir     : {nativeDir ?? "(plugin not found)"}");
if (nativeDir is null) return 2;
string pluginPath = Path.Combine(nativeDir, "onnxruntime_providers_qnn.dll");

string epName = QnnEpHelper.GetEpName();
Console.WriteLine($"QnnEpHelper    : GetEpName() = {epName}; GetEpNames() = {string.Join(", ", QnnEpHelper.GetEpNames())}");

// ---------------------------------------------------------------- A. provider list
Section("A. GetAvailableProviders before / after registering the plugin");
Console.WriteLine($"before : {string.Join(", ", OrtEnv.Instance().GetAvailableProviders())}");
OrtEnv.Instance().RegisterExecutionProviderLibrary(epName, pluginPath);
Console.WriteLine($"after  : {string.Join(", ", OrtEnv.Instance().GetAvailableProviders())}");

// ---------------------------------------------------------------- B. device enumeration
Section("B. GetEpDevices — an availability check that does not need a model");
var devices = OrtEnv.Instance().GetEpDevices();
foreach (var d in devices)
{
    Console.WriteLine($"{d.EpName,-26} {d.HardwareDevice.Type,-4} vendor={d.EpVendor} hw={d.HardwareDevice.Vendor}");
}
var qnnNpu = devices.Where(d => d.EpName == epName && d.HardwareDevice.Type == OrtHardwareDeviceType.NPU).ToList();
Console.WriteLine($"QNN NPU devices found: {qnnNpu.Count}");

// ---------------------------------------------------------------- C. attachment strategies
Section("C. Node placement by attachment strategy");
var strategies = new (string Name, Action<SessionOptions> Attach)[]
{
    ("none (baseline)", _ => { }),
    ("AppendExecutionProvider(\"QNN\", dict)", so => so.AppendExecutionProvider("QNN", new Dictionary<string, string>
    {
        ["backend_path"] = "QnnHtp.dll",
        ["htp_performance_mode"] = "burst",
    })),
    ("SetEpSelectionPolicy(PREFER_NPU)", so => so.SetEpSelectionPolicy(ExecutionProviderDevicePolicy.PREFER_NPU)),
    ("AppendExecutionProvider(env, devices, options)", so => so.AppendExecutionProvider(
        OrtEnv.Instance(), qnnNpu, new Dictionary<string, string> { ["htp_performance_mode"] = "burst" })),
    ("  ... with a bogus option value", so => so.AppendExecutionProvider(
        OrtEnv.Instance(), qnnNpu, new Dictionary<string, string> { ["htp_performance_mode"] = "not_a_mode" })),
};
foreach (var (name, attach) in strategies)
{
    Console.WriteLine($"{name,-48} {Try(() => Placement(modelPath, attach))}");
}

// ---------------------------------------------------------------- D. strict mode
Section("D. session.disable_cpu_ep_fallback=1 (a silent fallback becomes an error)");
Console.WriteLine($"{"policy PREFER_NPU",-48} {Try(() => Placement(modelPath, so =>
{
    so.SetEpSelectionPolicy(ExecutionProviderDevicePolicy.PREFER_NPU);
    so.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");
}))}");
Console.WriteLine($"{"explicit devices + options",-48} {Try(() => Placement(modelPath, so =>
{
    so.AppendExecutionProvider(OrtEnv.Instance(), qnnNpu, new Dictionary<string, string> { ["htp_performance_mode"] = "burst" });
    so.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");
}))}");
Console.WriteLine($"{"no provider attached (expect refusal)",-48} {Try(() => Placement(modelPath, so =>
    so.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1")))}");

// ---------------------------------------------------------------- E. context cache
Section("E. Context cache through ep.context_* session options");
string ctxPath = Path.Combine(work, $"probe_ctx_{(aot ? "aot" : "jit")}.onnx");
foreach (var f in Directory.GetFiles(work, Path.GetFileNameWithoutExtension(ctxPath) + "*")) File.Delete(f);
Console.WriteLine(Try(() =>
{
    var sw = Stopwatch.StartNew();
    using (var so = Npu())
    {
        so.AddSessionConfigEntry("ep.context_enable", "1");
        so.AddSessionConfigEntry("ep.context_file_path", ctxPath);
        so.AddSessionConfigEntry("ep.context_embed_mode", "0");
        using var s = new InferenceSession(modelPath, so);
    }
    double first = sw.Elapsed.TotalMilliseconds;
    string files = string.Join(", ", Directory.GetFiles(work, Path.GetFileNameWithoutExtension(ctxPath) + "*")
        .Select(f => $"{Path.GetFileName(f)} ({new FileInfo(f).Length / 1024.0:F0} KB)"));

    sw.Restart();
    using (var so = Npu()) { using var s = new InferenceSession(modelPath, so); }
    double plain = sw.Elapsed.TotalMilliseconds;

    sw.Restart();
    using (var so = Npu()) { using var s = new InferenceSession(ctxPath, so); }
    double cached = sw.Elapsed.TotalMilliseconds;

    return $"compile+write {first:F0} ms | plain load {plain:F0} ms | load from cache {cached:F0} ms\n  wrote: {files}";
}));

// ---------------------------------------------------------------- F. model compiler
Section("F. OrtModelCompilationOptions.CompileModel (Atlas: failed on ORT 1.27 and 1.30)");
string compiledPath = Path.Combine(work, $"probe_compiled_{(aot ? "aot" : "jit")}.onnx");
foreach (var f in Directory.GetFiles(work, Path.GetFileNameWithoutExtension(compiledPath) + "*")) File.Delete(f);
Console.WriteLine(Try(() =>
{
    using var so = Npu();
    using var co = new OrtModelCompilationOptions(so);
    co.SetInputModelPath(modelPath);
    co.SetOutputModelPath(compiledPath);
    co.SetEpContextEmbedMode(false);
    co.SetFlags(OrtCompileApiFlags.ERROR_IF_NO_NODES_COMPILED);
    co.CompileModel();
    return "compiled -> " + Placement(compiledPath, s =>
    {
        s.AppendExecutionProvider(OrtEnv.Instance(), qnnNpu, new Dictionary<string, string>());
        s.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");
    });
}));

return 0;

// ================================================================ helpers
SessionOptions Npu()
{
    var so = new SessionOptions();
    so.AppendExecutionProvider(OrtEnv.Instance(), qnnNpu, new Dictionary<string, string> { ["htp_performance_mode"] = "burst" });
    so.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");
    return so;
}

static void Section(string title) => Console.WriteLine($"\n--- {title}");

static string Try(Func<string> f)
{
    try { return f(); }
    catch (Exception ex) { return $"THREW {ex.GetType().Name}: {ex.Message.Split('\n')[0].Trim()}"; }
}

// Runs the model once and counts which provider each node executed on, read from the
// ORT profiler. A successful Run() alone says nothing about placement.
static string Placement(string model, Action<SessionOptions> attach)
{
    using var so = new SessionOptions();
    so.EnableProfiling = true;
    so.ProfileOutputPathPrefix = Path.Combine(Path.GetTempPath(), $"neonsift_qnn_{Guid.NewGuid():N}");
    attach(so);

    using var session = new InferenceSession(model, so);
    var inputs = new List<NamedOnnxValue>();
    foreach (var kv in session.InputMetadata)
    {
        int[] dims = kv.Value.Dimensions.Select(d => d < 0 ? 1 : d).ToArray();
        int count = dims.Aggregate(1, (a, b) => a * b);
        Type t = kv.Value.ElementType;
        inputs.Add(
            t == typeof(byte) ? NamedOnnxValue.CreateFromTensor(kv.Key, new DenseTensor<byte>(new byte[count], dims)) :
            t == typeof(sbyte) ? NamedOnnxValue.CreateFromTensor(kv.Key, new DenseTensor<sbyte>(new sbyte[count], dims)) :
            t == typeof(ushort) ? NamedOnnxValue.CreateFromTensor(kv.Key, new DenseTensor<ushort>(new ushort[count], dims)) :
            t == typeof(int) ? NamedOnnxValue.CreateFromTensor(kv.Key, new DenseTensor<int>(new int[count], dims)) :
            NamedOnnxValue.CreateFromTensor(kv.Key, new DenseTensor<float>(new float[count], dims)));
    }

    using (session.Run(inputs)) { }
    string profile = session.EndProfiling();

    var counts = new Dictionary<string, int>();
    using (var doc = JsonDocument.Parse(File.ReadAllText(profile)))
    {
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.TryGetProperty("cat", out var cat) && cat.GetString() == "Node" &&
                e.TryGetProperty("args", out var a) && a.TryGetProperty("provider", out var pv))
            {
                string name = pv.GetString() ?? "?";
                counts[name] = counts.GetValueOrDefault(name) + 1;
            }
        }
    }
    File.Delete(profile);
    return counts.Count == 0
        ? "ran (no node events)"
        : "ran: " + string.Join(", ", counts.OrderByDescending(c => c.Value).Select(c => $"{c.Key}={c.Value}"));
}
