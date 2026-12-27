using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NeonSift.Engine.Ingestion;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Imaging;
using Windows.Win32.System.Com;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;

namespace NeonSift.Engine.Media.Wic;

/// <summary>
/// Decoding and encoding through the Windows Imaging Component. COM is called through
/// CsWin32's blittable structs and function pointers, with no runtime marshalling, so this
/// works under Native AOT. Every COM object taken here is released in a <c>finally</c>.
/// <para>
/// The WIC factory is free-threaded. The constructor keeps the process's multithreaded
/// apartment alive, so any worker thread can call in without initialising COM itself.
/// </para>
/// </summary>
[SupportedOSPlatform("windows8.0")]
internal sealed unsafe class WicImageCodec : IImageCodec, IDisposable
{
    private const int ComponentNotFound = unchecked((int)0x88982F50);
    private const int UnknownImageFormat = unchecked((int)0x88982F07);
    private const uint StatNoName = 1;

    // Where the EXIF directories live differs by container: JPEG wraps them in APP1,
    // TIFF-based files (and the codecs that present themselves as such) do not.
    private static readonly string[] s_ifdRoots = ["/app1/ifd", "/ifd"];

    private readonly CO_MTA_USAGE_COOKIE _apartment;
    private IWICImagingFactory* _factory;

    public WicImageCodec()
    {
        PInvoke.CoIncrementMTAUsage(out _apartment).ThrowOnFailure();

        var clsid = PInvoke.CLSID_WICImagingFactory;
        var iid = IWICImagingFactory.IID_Guid;
        IWICImagingFactory* factory;
        var created = PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_INPROC_SERVER, &iid, (void**)&factory);
        if (created.Failed)
        {
            PInvoke.CoDecrementMTAUsage(_apartment);
            created.ThrowOnFailure();
        }

        _factory = factory;
        DecodableMediaTypes = FindDecodableMediaTypes();
    }

    public IReadOnlySet<string> DecodableMediaTypes { get; }

    public DecodedImage Decode(string path, string mediaType, int maxLongEdge)
    {
        ObjectDisposedException.ThrowIf(_factory == null, this);

        // Opened by us, not by WIC, so the sharing mode is ours: reading never stops another
        // program from writing, renaming or deleting the file.
        using var file = File.OpenHandle(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);

        IWICBitmapDecoder* decoder = null;
        IWICBitmapFrameDecode* frame = null;
        IWICBitmapSource* preview = null;
        IWICFormatConverter* converter = null;
        IWICBitmapScaler* scaler = null;

        try
        {
            decoder = _factory->CreateDecoderFromFileHandle(
                (nuint)file.DangerousGetHandle(), (Guid*)null, WICDecodeOptions.WICDecodeMetadataCacheOnDemand);
            decoder->GetFrame(0, &frame);

            var metadata = ReadMetadata(frame);
            frame->GetSize(out var frameWidth, out var frameHeight);

            // HEIF and AVIF carry their rotation in the container and the decoder applies it,
            // so the EXIF value must not be applied a second time.
            var orientation = mediaType is "heif" or "avif" ? 1 : metadata.Orientation ?? 1;

            // Camera raw files almost always embed a full JPEG rendering. Decoding that is far
            // cheaper than developing the sensor data, and good enough for a thumbnail.
            var source = (IWICBitmapSource*)frame;
            if (mediaType.StartsWith("raw:", StringComparison.Ordinal) && TryGetPreview(decoder, maxLongEdge, out preview))
            {
                source = preview;
            }

            source->GetSize(out var width, out var height);
            if (width == 0 || height == 0 || frameWidth == 0 || frameHeight == 0)
            {
                throw new InvalidDataException("The image has no pixels.");
            }

            var (targetWidth, targetHeight) = Fit((int)width, (int)height, maxLongEdge);

            // Convert first (CMYK, 16-bit, palette and alpha all become plain BGR), then scale.
            // WIC pulls scanlines through the chain, so the full-size image is never held in memory.
            _factory->CreateFormatConverter(&converter);
            var bgr = PInvoke.GUID_WICPixelFormat24bppBGR;
            converter->Initialize(
                source, &bgr, WICBitmapDitherType.WICBitmapDitherTypeNone, null, 0, WICBitmapPaletteType.WICBitmapPaletteTypeCustom);

            var final = (IWICBitmapSource*)converter;
            if (targetWidth != width || targetHeight != height)
            {
                _factory->CreateBitmapScaler(&scaler);
                scaler->Initialize(
                    (IWICBitmapSource*)converter, (uint)targetWidth, (uint)targetHeight,
                    WICBitmapInterpolationMode.WICBitmapInterpolationModeFant);
                final = (IWICBitmapSource*)scaler;
            }

            var pixels = new byte[targetWidth * 3 * targetHeight];
            fixed (byte* buffer = pixels)
            {
                // The decode happens here; a damaged file fails here.
                final->CopyPixels(null, (uint)(targetWidth * 3), (uint)pixels.Length, buffer);
            }

            var upright = Orientation.Apply(new PixelBuffer(targetWidth, targetHeight, pixels), orientation);
            var swap = Orientation.SwapsAxes(orientation);
            return new DecodedImage(
                upright,
                (int)(swap ? frameHeight : frameWidth),
                (int)(swap ? frameWidth : frameHeight),
                metadata);
        }
        catch (Exception ex) when (ex is not (ImageDecodeException or OperationCanceledException))
        {
            // WIC reports everything as an HRESULT, which arrives here as one of several
            // exception types. Whatever it is, it is about this file: say which kind and pass it up.
            throw new ImageDecodeException(Classify(ex.HResult, mediaType), mediaType, ex);
        }
        finally
        {
            Release(ref scaler);
            Release(ref converter);
            Release(ref preview);
            Release(ref frame);
            Release(ref decoder);
        }
    }

    public byte[] EncodeJpeg(PixelBuffer image, int maxLongEdge) => Encode(image, maxLongEdge, PInvoke.GUID_ContainerFormatJpeg);

    /// <summary>Encodes in any container WIC can write. Thumbnails are JPEG; tests also write PNG and TIFF.</summary>
    internal byte[] Encode(PixelBuffer image, int maxLongEdge, Guid container)
    {
        ObjectDisposedException.ThrowIf(_factory == null, this);
        if (image.Width <= 0 || image.Height <= 0 || image.Bgr.Length != image.Stride * image.Height)
        {
            throw new ArgumentException("The pixel buffer does not match its dimensions.", nameof(image));
        }

        IWICBitmap* bitmap = null;
        IWICBitmapScaler* scaler = null;
        IStream* stream = null;
        IWICBitmapEncoder* encoder = null;
        IWICBitmapFrameEncode* frame = null;

        try
        {
            var bgr = PInvoke.GUID_WICPixelFormat24bppBGR;
            fixed (byte* pixels = image.Bgr)
            {
                // Copies the pixels, so the bitmap does not depend on the managed array afterwards.
                _factory->CreateBitmapFromMemory(
                    (uint)image.Width, (uint)image.Height, &bgr, (uint)image.Stride, (uint)image.Bgr.Length, pixels, &bitmap);
            }

            var source = (IWICBitmapSource*)bitmap;
            var (width, height) = Fit(image.Width, image.Height, maxLongEdge);
            if (width != image.Width || height != image.Height)
            {
                _factory->CreateBitmapScaler(&scaler);
                scaler->Initialize(source, (uint)width, (uint)height, WICBitmapInterpolationMode.WICBitmapInterpolationModeFant);
                source = (IWICBitmapSource*)scaler;
            }

            PInvoke.CreateStreamOnHGlobal(default, true, &stream).ThrowOnFailure();
            encoder = _factory->CreateEncoder(&container, null);
            encoder->Initialize(stream, WICBitmapEncoderCacheOption.WICBitmapEncoderNoCache);
            encoder->CreateNewFrame(&frame, null);
            frame->Initialize(null);
            frame->SetSize((uint)width, (uint)height);
            frame->SetPixelFormat(&bgr);
            frame->WriteSource(source, null);
            frame->Commit();
            encoder->Commit();

            stream->Stat(out var stat, StatNoName);
            var encoded = new byte[checked((int)stat.cbSize)];
            stream->Seek(0, SeekOrigin.Begin);

            var total = 0;
            while (total < encoded.Length)
            {
                stream->Read(encoded.AsSpan(total), out var read).ThrowOnFailure();
                if (read == 0)
                {
                    throw new EndOfStreamException("The encoder's output stream ended early.");
                }

                total += (int)read;
            }

            return encoded;
        }
        finally
        {
            Release(ref frame);
            Release(ref encoder);
            Release(ref stream);
            Release(ref scaler);
            Release(ref bitmap);
        }
    }

    public void Dispose()
    {
        if (_factory == null)
        {
            return;
        }

        Release(ref _factory);
        PInvoke.CoDecrementMTAUsage(_apartment);
    }

    /// <summary>The largest size with the same shape that fits the long edge. Never larger than the original.</summary>
    internal static (int Width, int Height) Fit(int width, int height, int maxLongEdge)
    {
        var longEdge = Math.Max(width, height);
        if (longEdge <= maxLongEdge)
        {
            return (width, height);
        }

        var scale = (double)maxLongEdge / longEdge;
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>
    /// WIC answers "component not found" both for a format with no codec installed and for
    /// bytes no codec recognises. What tells them apart is whether this machine has a decoder
    /// for the kind of file the name says it is.
    /// </summary>
    private ImageDecodeFailure Classify(int hresult, string mediaType) =>
        hresult is ComponentNotFound or UnknownImageFormat && !DecodableMediaTypes.Contains(mediaType)
            ? ImageDecodeFailure.CodecNotInstalled
            : ImageDecodeFailure.CannotDecode;

    private static bool TryGetPreview(IWICBitmapDecoder* decoder, int maxLongEdge, out IWICBitmapSource* preview)
    {
        IWICBitmapSource* candidate = null;
        try
        {
            decoder->GetPreview(&candidate);
            candidate->GetSize(out var width, out var height);

            // Some files only embed a stamp-sized preview; that would make a blurry thumbnail.
            if (Math.Max(width, height) >= Math.Min(maxLongEdge, 1024))
            {
                preview = candidate;
                candidate = null;
                return true;
            }
        }
        catch (Exception ex) when (ex is COMException or NotSupportedException or NotImplementedException or ArgumentException)
        {
            // No embedded preview, which is normal: the caller decodes the frame itself.
        }
        finally
        {
            Release(ref candidate);
        }

        preview = null;
        return false;
    }

    private static ImageMetadata ReadMetadata(IWICBitmapFrameDecode* frame)
    {
        IWICMetadataQueryReader* reader = null;
        try
        {
            try
            {
                frame->GetMetadataQueryReader(&reader);
            }
            catch (Exception ex) when (ex is COMException or NotSupportedException or NotImplementedException)
            {
                // The format has no metadata (BMP, some raw codecs). Normal.
                return ImageMetadata.None;
            }

            // The "System." names are WIC's cross-format policies: one name finds the value
            // wherever the container keeps it.
            var orientation = ReadUInt16(reader, "System.Photo.Orientation");

            // Capture time and position are read by tag number: the policy for the date turns
            // it into a machine-local timestamp, losing what the camera wrote, and there is no
            // single policy for a coordinate.
            string? captured = null, offset = null;
            double? latitude = null, longitude = null;
            foreach (var root in s_ifdRoots)
            {
                captured ??= ReadString(reader, root + "/exif/{ushort=36867}");                // DateTimeOriginal
                offset ??= captured is null ? null : ReadString(reader, root + "/exif/{ushort=36881}"); // OffsetTimeOriginal
                latitude ??= ReadCoordinate(reader, root + "/gps/{ushort=2}", root + "/gps/{ushort=1}", 90);
                longitude ??= ReadCoordinate(reader, root + "/gps/{ushort=4}", root + "/gps/{ushort=3}", 180);
            }

            var (time, offsetMinutes) = ExifText.ParseCaptureTime(captured, offset);

            return new ImageMetadata(
                time,
                offsetMinutes,
                ReadString(reader, "System.Photo.CameraManufacturer"),
                ReadString(reader, "System.Photo.CameraModel"),
                ReadString(reader, "System.Photo.LensModel"),
                orientation is >= 1 and <= 8 ? orientation : null,
                // A position needs both halves.
                latitude is not null && longitude is not null ? latitude : null,
                latitude is not null && longitude is not null ? longitude : null);
        }
        finally
        {
            Release(ref reader);
        }
    }

    /// <summary>
    /// Reads one metadata value. Calls through the vtable directly so that "not present",
    /// the usual answer, is an HRESULT and not an exception.
    /// </summary>
    private static bool TryGetValue(IWICMetadataQueryReader* reader, string name, out PROPVARIANT value)
    {
        // IUnknown takes slots 0-2; GetContainerFormat, GetLocation, GetMetadataByName follow.
        var getMetadataByName = (delegate* unmanaged[Stdcall]<IWICMetadataQueryReader*, char*, PROPVARIANT*, int>)(*(void***)reader)[5];

        PROPVARIANT result = default;
        int hresult;
        fixed (char* text = name)
        {
            hresult = getMetadataByName(reader, text, &result);
        }

        if (hresult >= 0)
        {
            value = result;
            return true;
        }

        // Usually "not found". Anything else is a malformed block and is treated the same:
        // the photo still gets its thumbnail, it just has no value for this field.
        PInvoke.PropVariantClear(ref result);
        value = default;
        return false;
    }

    private static string? ReadString(IWICMetadataQueryReader* reader, string name)
    {
        if (!TryGetValue(reader, name, out var value))
        {
            return null;
        }

        try
        {
            ref var data = ref value.Anonymous.Anonymous;
            return data.vt switch
            {
                VARENUM.VT_LPSTR when data.Anonymous.pszVal.Value != null =>
                    ExifText.Decode(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(data.Anonymous.pszVal.Value)),
                VARENUM.VT_LPWSTR => ExifText.Clean(Marshal.PtrToStringUni((nint)data.Anonymous.pwszVal.Value)),
                _ => null,
            };
        }
        finally
        {
            PInvoke.PropVariantClear(ref value);
        }
    }

    private static int? ReadUInt16(IWICMetadataQueryReader* reader, string name)
    {
        if (!TryGetValue(reader, name, out var value))
        {
            return null;
        }

        try
        {
            ref var data = ref value.Anonymous.Anonymous;
            return data.vt switch
            {
                VARENUM.VT_UI2 => data.Anonymous.uiVal,
                VARENUM.VT_UI1 => data.Anonymous.bVal,
                VARENUM.VT_UI4 when data.Anonymous.ulVal <= ushort.MaxValue => (int)data.Anonymous.ulVal,
                _ => null,
            };
        }
        finally
        {
            PInvoke.PropVariantClear(ref value);
        }
    }

    private static double? ReadCoordinate(IWICMetadataQueryReader* reader, string name, string referenceName, double limit)
    {
        if (!TryGetValue(reader, name, out var value))
        {
            return null;
        }

        try
        {
            Span<double> parts = stackalloc double[3];
            ref var data = ref value.Anonymous.Anonymous;

            if (data.vt == (VARENUM.VT_VECTOR | VARENUM.VT_UI8) && data.Anonymous.cauh.cElems == 3 && data.Anonymous.cauh.pElems != null)
            {
                // EXIF rationals: numerator in the low half, denominator in the high half.
                for (var i = 0; i < 3; i++)
                {
                    var rational = data.Anonymous.cauh.pElems[i];
                    var denominator = (uint)(rational >> 32);
                    if (denominator == 0)
                    {
                        return null;
                    }

                    parts[i] = (double)(uint)rational / denominator;
                }
            }
            else if (data.vt == (VARENUM.VT_VECTOR | VARENUM.VT_R8) && data.Anonymous.cadbl.cElems == 3 && data.Anonymous.cadbl.pElems != null)
            {
                new ReadOnlySpan<double>(data.Anonymous.cadbl.pElems, 3).CopyTo(parts);
            }
            else
            {
                return null;
            }

            return ExifText.ParseCoordinate(parts, ReadString(reader, referenceName), limit);
        }
        finally
        {
            PInvoke.PropVariantClear(ref value);
        }
    }

    private HashSet<string> FindDecodableMediaTypes()
    {
        var mediaTypes = new HashSet<string>(StringComparer.Ordinal);
        IEnumUnknown* decoders = null;
        try
        {
            _factory->CreateComponentEnumerator(
                (uint)WICComponentType.WICDecoder, (uint)WICComponentEnumerateOptions.WICComponentEnumerateDefault, &decoders);

            var extensions = stackalloc char[1024];
            while (true)
            {
                IUnknown* unknown = null;
                IWICBitmapCodecInfo* info = null;
                try
                {
                    if (decoders->Next(1, &unknown, out var fetched).Value != 0 || fetched == 0)
                    {
                        break;
                    }

                    if (unknown->QueryInterface(out info).Failed)
                    {
                        continue;
                    }

                    uint length;
                    info->GetFileExtensions(1024, new PWSTR(extensions), &length);

                    // ".jpeg,.jpe,.jpg,..." including a terminating null in the count.
                    var list = new ReadOnlySpan<char>(extensions, (int)Math.Min(length, 1024)).TrimEnd('\0');
                    foreach (var range in list.Split(','))
                    {
                        if (MediaTypes.FromFileName(list[range]) is { } mediaType)
                        {
                            mediaTypes.Add(mediaType);
                        }
                    }
                }
                catch (COMException)
                {
                    // A badly registered codec must not hide the others.
                }
                finally
                {
                    Release(ref info);
                    Release(ref unknown);
                }
            }
        }
        finally
        {
            Release(ref decoders);
        }

        return mediaTypes;
    }

    private static void Release<T>(ref T* pointer)
        where T : unmanaged
    {
        if (pointer != null)
        {
            ((IUnknown*)pointer)->Release();
            pointer = null;
        }
    }
}
