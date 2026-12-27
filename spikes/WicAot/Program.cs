// Spike #21 — Windows Imaging Component from a Native AOT executable.
//
// Uses CsWin32 with allowMarshaling=false: COM interfaces are generated as blittable
// structs called through function pointers, so there is no runtime COM marshalling
// for the AOT compiler to object to.
//
// With no arguments it works on a synthetic 24 MP JPEG it writes itself.
// Pass image paths (JPEG, HEIC, RAW ...) to test real files.
using System.Diagnostics;
using System.Runtime;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Imaging;
using Windows.Win32.System.Com;

unsafe
{
    Console.WriteLine($"mode: {(JitInfo.GetCompiledMethodCount() == 0 ? "Native AOT" : "JIT")}");
    PInvoke.CoInitializeEx(COINIT.COINIT_MULTITHREADED).ThrowOnFailure();
    PInvoke.CoCreateInstance(PInvoke.CLSID_WICImagingFactory, null, CLSCTX.CLSCTX_INPROC_SERVER, out IWICImagingFactory* factory)
        .ThrowOnFailure();

    string work = Path.Combine(Path.GetTempPath(), "neonsift-wic-spike");
    Directory.CreateDirectory(work);

    // ------------------------------------------------------------ installed decoders
    Console.WriteLine("\n--- Installed WIC decoders");
    IEnumUnknown* e;
    factory->CreateComponentEnumerator((uint)WICComponentType.WICDecoder,
        (uint)WICComponentEnumerateOptions.WICComponentEnumerateDefault, &e);
    while (true)
    {
        IUnknown* unk;
        uint fetched;
        if (e->Next(1, &unk, &fetched).Value != 0 || fetched == 0) break;
        Guid iid = IWICBitmapCodecInfo.IID_Guid;
        IWICBitmapCodecInfo* info;
        if (unk->QueryInterface(&iid, (void**)&info).Succeeded)
        {
            Console.WriteLine($"{ReadString(info, friendly: true),-34} {ReadString(info, friendly: false)}");
            info->Release();
        }
        unk->Release();
    }
    e->Release();

    // ------------------------------------------------------------ test inputs
    var inputs = args.Where(File.Exists).ToList();
    if (inputs.Count == 0)
    {
        string synthetic = Path.Combine(work, "synthetic_24mp.jpg");
        WriteSyntheticJpeg(factory, synthetic, 6000, 4000);
        Console.WriteLine($"\nsynthetic input: {synthetic} ({new FileInfo(synthetic).Length / 1048576.0:F1} MB, 6000x4000)");
        inputs.Add(synthetic);
    }

    // ------------------------------------------------------------ thumbnails
    const uint LongEdge = 512;
    foreach (string input in inputs)
    {
        Console.WriteLine($"\n--- {Path.GetFileName(input)}");
        foreach (var (label, useTransform) in new[] { ("full decode + scaler", false), ("decoder-native downscale", true) })
        {
            try
            {
                string output = Path.Combine(work, $"{Path.GetFileNameWithoutExtension(input)}_{(useTransform ? "native" : "scaler")}.jpg");
                var times = new List<double>();
                string note = "";
                for (int i = 0; i < 6; i++)
                {
                    var sw = Stopwatch.StartNew();
                    note = Thumbnail(factory, input, output, LongEdge, useTransform);
                    times.Add(sw.Elapsed.TotalMilliseconds);
                }
                times.RemoveAt(0); // discard warm-up
                Console.WriteLine($"{label,-26} median {times.Order().ElementAt(times.Count / 2),7:F1} ms  " +
                                  $"(min {times.Min():F1}, max {times.Max():F1})  -> {new FileInfo(output).Length / 1024.0:F0} KB  {note}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"{label,-26} FAILED 0x{ex.HResult:X8} {ex.Message.Split('\n')[0].Trim()}");
            }
        }

        try
        {
            Console.WriteLine($"embedded preview           {Preview(factory, input)}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"embedded preview           none (0x{ex.HResult:X8})");
        }
    }

    factory->Release();
    return 0;
}

static unsafe string ReadString(IWICBitmapCodecInfo* info, bool friendly)
{
    char* buffer = stackalloc char[512];
    uint actual;
    if (friendly) info->GetFriendlyName(512, new PWSTR(buffer), &actual);
    else info->GetFileExtensions(512, new PWSTR(buffer), &actual);
    return new string(buffer);
}

static unsafe (uint W, uint H) Fit(uint w, uint h, uint longEdge)
{
    double scale = (double)longEdge / Math.Max(w, h);
    return scale >= 1 ? (w, h) : (Math.Max(1, (uint)Math.Round(w * scale)), Math.Max(1, (uint)Math.Round(h * scale)));
}

// Decode -> scale to the given long edge -> encode as JPEG.
static unsafe string Thumbnail(IWICImagingFactory* factory, string input, string output, uint longEdge, bool useTransform)
{
    IWICBitmapDecoder* decoder = factory->CreateDecoderFromFilename(
        input, null, GENERIC_ACCESS_RIGHTS.GENERIC_READ, WICDecodeOptions.WICDecodeMetadataCacheOnDemand);
    IWICBitmapFrameDecode* frame;
    decoder->GetFrame(0, &frame);
    uint w, h;
    frame->GetSize(&w, &h);
    var (tw, th) = Fit(w, h, longEdge);

    IWICBitmapSource* source = (IWICBitmapSource*)frame;
    IWICBitmap* reduced = null;
    string note = $"{w}x{h} -> {tw}x{th}";

    if (useTransform)
    {
        // JPEG (and some RAW codecs) can decode straight to 1/2, 1/4 or 1/8 size,
        // skipping most of the work. Ask for the closest size the decoder supports.
        Guid iid = IWICBitmapSourceTransform.IID_Guid;
        IWICBitmapSourceTransform* transform;
        ((IUnknown*)frame)->QueryInterface(&iid, (void**)&transform).ThrowOnFailure();
        uint cw = tw, ch = th;
        transform->GetClosestSize(&cw, &ch);
        Guid fmt = PInvoke.GUID_WICPixelFormat24bppBGR;
        uint stride = (cw * 3 + 3) & ~3u;
        byte[] pixels = new byte[stride * ch];
        fixed (byte* p = pixels)
        {
            transform->CopyPixels(null, cw, ch, &fmt, WICBitmapTransformOptions.WICBitmapTransformRotate0, stride, (uint)pixels.Length, p);
            factory->CreateBitmapFromMemory(cw, ch, &fmt, stride, (uint)pixels.Length, p, &reduced);
        }
        transform->Release();
        source = (IWICBitmapSource*)reduced;
        note += $" via {cw}x{ch}";
    }

    IWICBitmapScaler* scaler;
    factory->CreateBitmapScaler(&scaler);
    scaler->Initialize(source, tw, th, WICBitmapInterpolationMode.WICBitmapInterpolationModeFant);
    Encode(factory, (IWICBitmapSource*)scaler, output, tw, th);

    scaler->Release();
    if (reduced != null) reduced->Release();
    frame->Release();
    decoder->Release();
    return note;
}

static unsafe string Preview(IWICImagingFactory* factory, string input)
{
    IWICBitmapDecoder* decoder = factory->CreateDecoderFromFilename(
        input, null, GENERIC_ACCESS_RIGHTS.GENERIC_READ, WICDecodeOptions.WICDecodeMetadataCacheOnDemand);
    try
    {
        IWICBitmapSource* preview;
        decoder->GetPreview(&preview);
        uint w, h;
        preview->GetSize(&w, &h);
        preview->Release();
        return $"{w}x{h}";
    }
    finally
    {
        decoder->Release();
    }
}

static unsafe void Encode(IWICImagingFactory* factory, IWICBitmapSource* source, string path, uint w, uint h)
{
    IWICStream* stream;
    factory->CreateStream(&stream);
    stream->InitializeFromFilename(path, 0x40000000 /* GENERIC_WRITE */);

    Guid container = PInvoke.GUID_ContainerFormatJpeg;
    IWICBitmapEncoder* encoder = factory->CreateEncoder(&container, null);
    encoder->Initialize((IStream*)stream, WICBitmapEncoderCacheOption.WICBitmapEncoderNoCache);

    IWICBitmapFrameEncode* frame;
    encoder->CreateNewFrame(&frame, null);
    frame->Initialize(null);
    frame->SetSize(w, h);
    Guid fmt = PInvoke.GUID_WICPixelFormat24bppBGR;
    frame->SetPixelFormat(&fmt);
    frame->WriteSource(source, null);
    frame->Commit();
    encoder->Commit();

    frame->Release();
    encoder->Release();
    stream->Release();
}

static unsafe void WriteSyntheticJpeg(IWICImagingFactory* factory, string path, uint w, uint h)
{
    uint stride = w * 3;
    byte[] pixels = new byte[stride * h];
    var random = new Random(7);
    for (uint y = 0; y < h; y++)
    {
        for (uint x = 0; x < w; x++)
        {
            int i = (int)(y * stride + x * 3);
            int noise = random.Next(-12, 13);
            pixels[i] = (byte)Math.Clamp((int)(x * 255 / w) + noise, 0, 255);
            pixels[i + 1] = (byte)Math.Clamp((int)(y * 255 / h) + noise, 0, 255);
            pixels[i + 2] = (byte)Math.Clamp((int)((x + y) * 255 / (w + h)) + noise, 0, 255);
        }
    }

    Guid fmt = PInvoke.GUID_WICPixelFormat24bppBGR;
    IWICBitmap* bitmap;
    fixed (byte* p = pixels)
    {
        factory->CreateBitmapFromMemory(w, h, &fmt, stride, (uint)pixels.Length, p, &bitmap);
        Encode(factory, (IWICBitmapSource*)bitmap, path, w, h);
    }
    bitmap->Release();
}
