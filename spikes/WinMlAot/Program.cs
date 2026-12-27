// Spike #23 — obtaining the QNN provider through Windows ML's ExecutionProviderCatalog
// instead of bundling Qualcomm.ML.OnnxRuntime.QNN.
//
// This spike never downloads: it lists what the catalog offers, registers only providers
// that are already installed on the machine, and then tries the NPU.
using System.Runtime;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.Windows.AI.MachineLearning;

Console.WriteLine($"mode: {(JitInfo.GetCompiledMethodCount() == 0 ? "Native AOT" : "JIT")}");
Console.WriteLine($"ORT : {OrtEnv.Instance().GetVersionString()}");

var catalog = ExecutionProviderCatalog.GetDefault();

Console.WriteLine("\n--- Providers the catalog knows about for this machine");
foreach (var p in catalog.FindAllProviders())
{
    string version = "-";
    try { var v = p.PackageId?.Version; if (v is { } pv) version = $"{pv.Major}.{pv.Minor}.{pv.Build}.{pv.Revision}"; } catch { }
    Console.WriteLine($"{p.Name,-32} state={p.ReadyState,-11} cert={p.Certification,-10} version={version}");
    if (!string.IsNullOrEmpty(p.LibraryPath)) Console.WriteLine($"   {p.LibraryPath}");
}

Console.WriteLine("\n--- RegisterCertifiedAsync (already-installed providers only, no download)");
try
{
    await catalog.RegisterCertifiedAsync();
    Console.WriteLine("ok");
}
catch (Exception ex)
{
    Console.WriteLine($"THREW {ex.GetType().Name}: {ex.Message}");
}

Console.WriteLine("\n--- ORT devices after registration");
var devices = OrtEnv.Instance().GetEpDevices();
foreach (var d in devices) Console.WriteLine($"{d.EpName,-28} {d.HardwareDevice.Type}");

var npu = devices.Where(d => d.EpName == "QNNExecutionProvider" && d.HardwareDevice.Type == OrtHardwareDeviceType.NPU).ToList();
Console.WriteLine($"\n--- Probe graph on the NPU, CPU fallback disabled ({npu.Count} QNN NPU device(s))");
if (npu.Count == 0)
{
    Console.WriteLine("skipped: the QNN provider is not installed through Windows ML on this machine");
    return 0;
}

try
{
    using var so = new SessionOptions();
    so.AppendExecutionProvider(OrtEnv.Instance(), npu, new Dictionary<string, string> { ["htp_performance_mode"] = "burst" });
    so.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");
    using var session = new InferenceSession(Path.Combine(AppContext.BaseDirectory, "assets", "qnn_probe.onnx"), so);
    var inputs = session.InputMetadata.Select(kv =>
    {
        int[] dims = kv.Value.Dimensions.Select(x => x < 0 ? 1 : x).ToArray();
        int count = dims.Aggregate(1, (a, b) => a * b);
        return kv.Value.ElementType == typeof(byte)
            ? NamedOnnxValue.CreateFromTensor(kv.Key, new DenseTensor<byte>(new byte[count], dims))
            : NamedOnnxValue.CreateFromTensor(kv.Key, new DenseTensor<float>(new float[count], dims));
    }).ToList();
    using var results = session.Run(inputs);
    Console.WriteLine("ran with CPU fallback disabled -> the graph is on the NPU");
}
catch (Exception ex)
{
    Console.WriteLine($"THREW {ex.GetType().Name}: {ex.Message.Split('\n')[0]}");
}

return 0;
