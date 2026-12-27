// Spike #26 — SigLIP2 base patch16-224 (Qualcomm AI Hub ONNX export) from C#.
//
// Questions:
//   - do the quantized (w8a16) encoders run entirely on the Hexagon NPU, fallback disabled?
//   - what do session load, context caching and per-item inference cost?
//   - how far do NPU embeddings drift from the float CPU reference?
//
// Usage: SigLip2 [modelsDir] [imageDir ...]
//   modelsDir defaults to the repo's Git-ignored models/ folder.
//   image dirs default to the wallpapers that ship with Windows.
using System.Diagnostics;
using System.Numerics.Tensors;
using System.Runtime;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.Tokenizers;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Imaging;
using Windows.Win32.System.Com;

bool aot = JitInfo.GetCompiledMethodCount() == 0;
Console.WriteLine($"mode  : {(aot ? "Native AOT" : "JIT")}");
Console.WriteLine($"ORT   : {OrtEnv.Instance().GetVersionString()}");

string? modelsDir = args.FirstOrDefault(Directory.Exists);
if (modelsDir is null || !Directory.Exists(Path.Combine(modelsDir, "siglip2-float")))
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null && modelsDir is null; d = d.Parent)
    {
        string c = Path.Combine(d.FullName, "models");
        if (Directory.Exists(Path.Combine(c, "siglip2-float"))) modelsDir = c;
    }
}
if (modelsDir is null) { Console.WriteLine("models directory not found"); return 2; }
string floatDir = Path.Combine(modelsDir, "siglip2-float", "siglip2-onnx-float");
string quantDir = Path.Combine(modelsDir, "siglip2-w8a16", "siglip2-onnx-w8a16");
Console.WriteLine($"models: {modelsDir}");

string work = Path.Combine(Path.GetTempPath(), "neonsift-siglip2-spike");
Directory.CreateDirectory(work);

string pluginPath = Path.Combine(AppContext.BaseDirectory, "onnxruntime_providers_qnn.dll");
OrtEnv.Instance().RegisterExecutionProviderLibrary("QNNExecutionProvider", pluginPath);
var npu = OrtEnv.Instance().GetEpDevices()
    .Where(d => d.EpName == "QNNExecutionProvider" && d.HardwareDevice.Type == OrtHardwareDeviceType.NPU).ToList();
Console.WriteLine($"QNN NPU devices: {npu.Count}");
if (npu.Count == 0) return 3;

var quantMeta = Quant.Read(Path.Combine(quantDir, "metadata.json"));

// ---------------------------------------------------------------- A. session load
Section("A. Session load (plain, no cache). NPU sessions have CPU fallback disabled");
var encoders = new List<Encoder>();
foreach (string kind in new[] { "image", "text" })
{
    foreach (var (precision, dir) in new[] { ("float", floatDir), ("w8a16", quantDir) })
    {
        string path = Path.Combine(dir, $"{kind}_encoder_onnx", $"{kind}_encoder.onnx");
        foreach (bool onNpu in new[] { false, true })
        {
            string label = $"{kind,-5} {precision,-5} {(onNpu ? "NPU" : "CPU")}";
            try
            {
                var sw = Stopwatch.StartNew();
                using var so = onNpu ? Npu() : new SessionOptions();
                var session = new InferenceSession(path, so);
                Console.WriteLine($"{label}  loaded in {sw.Elapsed.TotalMilliseconds,8:F0} ms");
                encoders.Add(new Encoder(label, kind, precision, onNpu, session,
                    precision == "w8a16" ? quantMeta[kind] : null));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"{label}  FAILED: {First(ex)}");
            }
        }
    }
}

// ---------------------------------------------------------------- B. context cache
bool quick = args.Contains("--quick");
Section("B. Context cache (ep.context_*) on NPU");
foreach (var (precision, dir) in quick ? [] : new[] { ("float", floatDir), ("w8a16", quantDir) })
{
    foreach (string kind in new[] { "image", "text" })
    {
        string model = Path.Combine(dir, $"{kind}_encoder_onnx", $"{kind}_encoder.onnx");
        string ctx = Path.Combine(work, $"{kind}_{precision}_ctx_{(aot ? "aot" : "jit")}.onnx");
        foreach (var f in Directory.GetFiles(work, Path.GetFileNameWithoutExtension(ctx) + "*")) File.Delete(f);
        try
        {
            var sw = Stopwatch.StartNew();
            using (var so = Npu())
            {
                so.AddSessionConfigEntry("ep.context_enable", "1");
                so.AddSessionConfigEntry("ep.context_file_path", ctx);
                so.AddSessionConfigEntry("ep.context_embed_mode", "0");
                using var s = new InferenceSession(model, so);
            }
            double first = sw.Elapsed.TotalMilliseconds;
            string written = string.Join(", ", Directory.GetFiles(work, Path.GetFileNameWithoutExtension(ctx) + "*")
                .Select(f => $"{Path.GetFileName(f)} {new FileInfo(f).Length / 1048576.0:F1} MB"));
            var loads = new List<double>();
            for (int i = 0; i < 3; i++)
            {
                sw.Restart();
                using var so = Npu();
                using var s = new InferenceSession(ctx, so);
                loads.Add(sw.Elapsed.TotalMilliseconds);
            }
            Console.WriteLine($"{kind,-5} {precision,-5} compile+write {first,7:F0} ms | cached loads {string.Join(" / ", loads.Select(l => l.ToString("F0")))} ms");
            Console.WriteLine($"      {written}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{kind,-5} {precision,-5} FAILED: {First(ex)}");
        }
    }
}

// ---------------------------------------------------------------- C. model compiler
Section("C. OrtModelCompilationOptions.CompileModel on the real image encoders");
foreach (var (precision, dir) in quick ? [] : new[] { ("float", floatDir), ("w8a16", quantDir) })
{
    try
    {
        string compiled = Path.Combine(work, $"image_{precision}_compiled_{(aot ? "aot" : "jit")}.onnx");
        foreach (var f in Directory.GetFiles(work, Path.GetFileNameWithoutExtension(compiled) + "*")) File.Delete(f);
        var sw = Stopwatch.StartNew();
        using (var so = Npu())
        using (var co = new OrtModelCompilationOptions(so))
        {
            co.SetInputModelPath(Path.Combine(dir, "image_encoder_onnx", "image_encoder.onnx"));
            co.SetOutputModelPath(compiled);
            co.SetEpContextEmbedMode(false);
            co.SetFlags(OrtCompileApiFlags.ERROR_IF_NO_NODES_COMPILED);
            co.CompileModel();
        }
        double compileMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        using (var so = Npu()) { using var s = new InferenceSession(compiled, so); }
        Console.WriteLine($"{precision,-5} compiled in {compileMs:F0} ms; loads on NPU in {sw.Elapsed.TotalMilliseconds:F0} ms");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"{precision,-5} FAILED: {First(ex)[..Math.Min(160, First(ex).Length)]}");
    }
}

// ---------------------------------------------------------------- D. inputs
Section("D. Preprocessing (WIC decode -> 224x224 -> CHW float 0..1)");
var imageDirs = args.Where(a => Directory.Exists(a) && a != modelsDir).ToList();
if (imageDirs.Count == 0) imageDirs = [@"C:\Windows\Web\Wallpaper", @"C:\Windows\Web\Screen"];
var files = imageDirs.SelectMany(d => Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories))
    .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".heic" or ".webp")
    .Order().Take(200).ToList();
var images = new List<(string Name, float[] Chw)>();
var prep = new List<double>();
unsafe
{
    PInvoke.CoInitializeEx(COINIT.COINIT_MULTITHREADED).ThrowOnFailure();
    PInvoke.CoCreateInstance(PInvoke.CLSID_WICImagingFactory, null, CLSCTX.CLSCTX_INPROC_SERVER, out IWICImagingFactory* factory)
        .ThrowOnFailure();
    foreach (string f in files)
    {
        try
        {
            var sw = Stopwatch.StartNew();
            float[] chw = Imaging.Load(factory, f, 224);
            prep.Add(sw.Elapsed.TotalMilliseconds);
            images.Add((Path.GetRelativePath(Path.GetDirectoryName(Path.GetDirectoryName(f))!, f), chw));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"skip {f}: 0x{ex.HResult:X8}");
        }
    }
    factory->Release();
}
Console.WriteLine($"{images.Count} images; decode+resize median {Median(prep):F1} ms (min {prep.Min():F1}, max {prep.Max():F1})");
if (images.Count == 0) return 4;

// ---------------------------------------------------------------- D2. tokenizer
Section("D2. Tokenizer (Microsoft.ML.Tokenizers, SentencePiece model) against Hugging Face reference ids");
SentencePieceTokenizer tokenizer;
using (var stream = File.OpenRead(Path.Combine(modelsDir, "siglip2-tokenizer", "tokenizer.model")))
{
    tokenizer = SentencePieceTokenizer.Create(stream, false, true);
}
// Reference ids from the Python `tokenizers` library loading the repository's tokenizer.json.
var tokRef = new (string Text, int[] Ids)[]
{
    ("a photo of a mountain lake", [235250, 2686, 576, 476, 8180, 13492, 1]),
    ("This is a photo of a sandy beach at sunset.", [883, 603, 476, 2686, 576, 476, 36707, 8318, 696, 22097, 235265, 1]),
    ("café in Zürich, 2 dogs & a cat", [81453, 575, 170146, 5445, 235269, 235248, 235284, 12075, 724, 476, 4401, 1]),
    ("abstract colourful swirls", [4182, 67764, 213382, 1]),
    ("  multiple   spaces here ", [139, 38571, 140, 46633, 1517, 235248, 1]),
};
int tokOk = 0;
foreach (var (text, ids) in tokRef)
{
    int[] got = Tokenize(text).TakeWhile((id, i) => i < ids.Length).ToArray();
    bool ok = got.SequenceEqual(ids) && Tokenize(text).Skip(ids.Length).All(id => id == 0);
    if (ok) tokOk++;
    else Console.WriteLine($"MISMATCH \"{text}\"\n  expected {string.Join(",", ids)}\n  got      {string.Join(",", Tokenize(text).TakeWhile(id => id != 0))}");
}
Console.WriteLine($"{tokOk}/{tokRef.Length} prompts match");

string[] prompts =
[
    "a mountain landscape", "a lake", "the ocean", "a beach", "a forest", "a desert with sand dunes",
    "a city at night", "a sunset", "flowers", "an abstract colourful shape", "snow", "a river in a canyon",
    "a starry night sky", "a waterfall", "a glowing blue ribbon", "a dark abstract background",
    "a photo of a dog", "a plate of food", "a red sports car", "a person smiling",
];
var texts = prompts.Select(Tokenize).ToList();

// ---------------------------------------------------------------- E. latency
Section("E. Inference latency per item, batch 1 (5 warm-up runs discarded)");
var embeddings = new Dictionary<string, List<float[]>>();
foreach (var enc in encoders)
{
    int n = enc.Kind == "image" ? images.Count : texts.Count;
    for (int i = 0; i < 5; i++) Run(enc, i % n);
    var times = new List<double>();
    var outputs = new List<float[]>();
    int rounds = enc.OnNpu ? 5 : 2;
    for (int r = 0; r < rounds; r++)
    {
        for (int i = 0; i < n; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            float[] e = Run(enc, i);
            times.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            if (r == 0) outputs.Add(e);
        }
    }
    embeddings[enc.Label] = outputs;
    times.Sort();
    float norm = MathF.Sqrt(TensorPrimitives.Dot<float>(outputs[0], outputs[0]));
    Console.WriteLine($"{enc.Label}  median {Median(times),7:F2} ms  p90 {times[(int)(times.Count * 0.9)],7:F2}  min {times[0],7:F2}  " +
                      $"({times.Count} runs)  |emb|={norm:F3} dim={outputs[0].Length}");
}

// ---------------------------------------------------------------- F. agreement
Section("F. Agreement with the float CPU reference");
foreach (string kind in new[] { "image", "text" })
{
    string refLabel = $"{kind,-5} float CPU";
    if (!embeddings.TryGetValue(refLabel, out var reference)) continue;
    foreach (var (label, list) in embeddings.Where(kv => kv.Key.StartsWith(kind) && kv.Key != refLabel))
    {
        var cos = reference.Zip(list, Cosine).ToList();
        int top1 = 0;
        double overlap5 = 0, maxSimErr = 0;
        for (int q = 0; q < reference.Count; q++)
        {
            int[] a = Neighbours(reference, q), b = Neighbours(list, q);
            if (a[0] == b[0]) top1++;
            overlap5 += a.Take(5).Intersect(b.Take(5)).Count() / (double)Math.Min(5, a.Length);
            for (int j = 0; j < reference.Count; j++)
            {
                if (j != q) maxSimErr = Math.Max(maxSimErr, Math.Abs(Cosine(reference[q], reference[j]) - Cosine(list[q], list[j])));
            }
        }
        Console.WriteLine($"{label}  cosine to reference mean {cos.Average():F4} min {cos.Min():F4} | " +
                          $"nearest-neighbour match {top1}/{reference.Count} | top-5 overlap {overlap5 / reference.Count:P0} | " +
                          $"max pairwise-similarity error {maxSimErr:F4}");
    }
}

// ---------------------------------------------------------------- G. text -> image
Section("G. Text-to-image search (images and text both float on NPU), top 3 per prompt");
{
    var img = embeddings["image float NPU"];
    var txt = embeddings["text  float NPU"];
    for (int p = 0; p < prompts.Length; p++)
    {
        var top = Enumerable.Range(0, img.Count).OrderByDescending(i => Cosine(txt[p], img[i])).Take(3);
        Console.WriteLine($"{prompts[p],-30} {string.Join("  ", top.Select(i => $"{images[i].Name} {Cosine(txt[p], img[i]):F3}"))}");
    }
}

Section("H. Does the top-3 ranking survive mixing backends? (reference: text and images float on CPU)");
foreach (var (tl, il) in new[]
{
    ("text  float NPU", "image float NPU"), ("text  float CPU", "image float NPU"),
    ("text  w8a16 NPU", "image w8a16 NPU"), ("text  float CPU", "image w8a16 NPU"),
})
{
    if (!embeddings.ContainsKey(tl) || !embeddings.ContainsKey(il)) continue;
    int same1 = 0; double overlap3 = 0;
    for (int p = 0; p < prompts.Length; p++)
    {
        int[] a = Rank(embeddings["text  float CPU"][p], embeddings["image float CPU"]);
        int[] b = Rank(embeddings[tl][p], embeddings[il]);
        if (a[0] == b[0]) same1++;
        overlap3 += a.Take(3).Intersect(b.Take(3)).Count() / 3.0;
    }
    Console.WriteLine($"{tl} x {il}: same top hit {same1}/{prompts.Length}, top-3 overlap {overlap3 / prompts.Length:P0}");
}

Console.WriteLine($"\npeak working set: {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0:F0} MB");
foreach (var e in encoders) e.Session.Dispose();
return 0;

// ================================================================ helpers
SessionOptions Npu()
{
    var so = new SessionOptions();
    so.AppendExecutionProvider(OrtEnv.Instance(), npu, new Dictionary<string, string> { ["htp_performance_mode"] = "burst" });
    so.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");
    return so;
}

int[] Tokenize(string text)
{
    // SigLIP2: lower-case, append <eos> (1), pad with <pad> (0) to 64, truncate keeping <eos>.
    var ids = tokenizer.EncodeToIds(text.ToLowerInvariant(), addBeginningOfSentence: false, addEndOfSentence: true);
    int[] result = new int[64];
    for (int i = 0; i < Math.Min(64, ids.Count); i++) result[i] = ids[i];
    if (ids.Count > 64) result[63] = 1;
    return result;
}

static int[] Rank(float[] query, List<float[]> set) =>
    Enumerable.Range(0, set.Count).OrderByDescending(i => Cosine(query, set[i])).ToArray();

float[] Run(Encoder enc, int index)
{
    string inName = enc.Kind == "image" ? "image" : "input_ids";
    string outName = enc.Kind == "image" ? "image_embeds" : "text_embeds";
    using var runOptions = new RunOptions();
    OrtValue input;
    if (enc.Kind == "text")
    {
        input = OrtValue.CreateTensorValueFromMemory(texts[index], [1, 64]);
    }
    else if (enc.Quant is { } q)
    {
        float[] src = images[index].Chw;
        ushort[] data = new ushort[src.Length];
        for (int i = 0; i < src.Length; i++) data[i] = (ushort)Math.Clamp(MathF.Round(src[i] / q.InScale) + q.InZero, 0, 65535);
        input = OrtValue.CreateTensorValueFromMemory(data, [1, 3, 224, 224]);
    }
    else
    {
        input = OrtValue.CreateTensorValueFromMemory(images[index].Chw, [1, 3, 224, 224]);
    }

    using (input)
    using (var results = enc.Session.Run(runOptions, [inName], [input], [outName]))
    {
        if (enc.Quant is { } q)
        {
            var raw = results[0].GetTensorDataAsSpan<ushort>();
            float[] e = new float[raw.Length];
            for (int i = 0; i < raw.Length; i++) e[i] = (raw[i] - q.OutZero) * q.OutScale;
            return e;
        }
        return results[0].GetTensorDataAsSpan<float>().ToArray();
    }
}

static float Cosine(float[] a, float[] b) => TensorPrimitives.CosineSimilarity<float>(a, b);

static int[] Neighbours(List<float[]> set, int q) =>
    Enumerable.Range(0, set.Count).Where(i => i != q).OrderByDescending(i => Cosine(set[q], set[i])).ToArray();

static double Median(List<double> v) => v.Order().ElementAt(v.Count / 2);

static void Section(string title) => Console.WriteLine($"\n--- {title}");

static string First(Exception ex) => ex.Message.Split('\n')[0].Trim();

sealed record Encoder(string Label, string Kind, string Precision, bool OnNpu, InferenceSession Session, Quant? Quant);

sealed record Quant(float InScale, int InZero, float OutScale, int OutZero)
{
    // Reads the affine quantization parameters AI Hub ships in metadata.json.
    public static Dictionary<string, Quant> Read(string path)
    {
        var result = new Dictionary<string, Quant>();
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        foreach (var file in doc.RootElement.GetProperty("model_files").EnumerateArray())
        {
            string kind = file.GetProperty("filename").GetString()!.StartsWith("image") ? "image" : "text";
            var (inScale, inZero) = Params(file.GetProperty("inputs")[0]);
            var (outScale, outZero) = Params(file.GetProperty("outputs")[0]);
            result[kind] = new Quant(inScale, inZero, outScale, outZero);
        }
        return result;

        static (float, int) Params(JsonElement io) =>
            io.TryGetProperty("quantization_parameters", out var q)
                ? (q.TryGetProperty("scale", out var s) ? s.GetSingle() : 1f,
                   q.TryGetProperty("zero_point", out var z) ? z.GetInt32() : 0)
                : (1f, 0);
    }
}

static unsafe class Imaging
{
    // SigLIP preprocessing: resize straight to size x size (no crop), RGB, scaled to 0..1.
    // Mean/std normalisation is inside the exported graph.
    public static float[] Load(IWICImagingFactory* factory, string path, uint size)
    {
        IWICBitmapDecoder* decoder = factory->CreateDecoderFromFilename(
            path, null, GENERIC_ACCESS_RIGHTS.GENERIC_READ, WICDecodeOptions.WICDecodeMetadataCacheOnDemand);
        IWICBitmapFrameDecode* frame;
        decoder->GetFrame(0, &frame);

        IWICFormatConverter* converter;
        factory->CreateFormatConverter(&converter);
        Guid fmt = PInvoke.GUID_WICPixelFormat24bppBGR;
        converter->Initialize((IWICBitmapSource*)frame, &fmt, WICBitmapDitherType.WICBitmapDitherTypeNone, null, 0,
            WICBitmapPaletteType.WICBitmapPaletteTypeCustom);

        IWICBitmapScaler* scaler;
        factory->CreateBitmapScaler(&scaler);
        scaler->Initialize((IWICBitmapSource*)converter, size, size, WICBitmapInterpolationMode.WICBitmapInterpolationModeFant);

        uint stride = size * 3;
        byte[] bgr = new byte[stride * size];
        fixed (byte* p = bgr)
        {
            scaler->CopyPixels(null, stride, (uint)bgr.Length, p);
        }
        scaler->Release();
        converter->Release();
        frame->Release();
        decoder->Release();

        int plane = (int)(size * size);
        float[] chw = new float[3 * plane];
        for (int i = 0; i < plane; i++)
        {
            chw[i] = bgr[i * 3 + 2] / 255f;
            chw[plane + i] = bgr[i * 3 + 1] / 255f;
            chw[2 * plane + i] = bgr[i * 3] / 255f;
        }
        return chw;
    }
}
