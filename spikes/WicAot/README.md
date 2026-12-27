# Spike #21 — Windows Imaging Component under Native AOT

**Question:** can the Native AOT engine decode, scale and encode images through WIC?

**Answer:** yes. Go with WIC through CsWin32. Real HEIF and RAW files are still to be tested.

Run on 2026-12-26: Snapdragon X2 Elite, Windows 10.0.28120, .NET SDK 11.0.101,
`Microsoft.Windows.CsWin32` 0.3.382. Results were the same under the JIT and as a Native AOT
executable.

## Findings

- **Interop approach:** CsWin32 with `"allowMarshaling": false`. COM interfaces become blittable
  structs called through function pointers, so the AOT compiler has nothing to warn about:
  **zero trim/AOT warnings**, and the whole executable is 1.2 MB. The cost is `unsafe` code and
  manual `Release()` calls, which the engine should hide behind a small safe wrapper.
- **Speed:** a synthetic 24 MP JPEG (6000x4000, 6.9 MB) to a 512 px JPEG thumbnail takes a median
  of **60 ms** on one thread, decode and encode included. That is about 16 per second per core.
- **Decoder-native downscaling made no difference** (60.5 ms against 60.3 ms). Asking the JPEG
  decoder for a reduced size through `IWICBitmapSourceTransform` and then scaling costs the same
  as handing the full frame to the WIC scaler. Use the simpler path.
- **Codecs on this machine:** HEIF/AVIF, WebP, JPEG XL, DNG, and the Microsoft Raw Image Decoder
  (covering `.RW2`, `.ARW`, `.CR3`, `.NEF`, `.RAF`, `.ORF` and others) are all installed. They are
  Store-delivered extensions, so other machines may lack them. The enumeration in this spike is
  how the engine can report which formats it can open.
- Windows-only API analyzer warnings (CA1416) appear unless the project targets a Windows TFM
  or guards the calls; the engine should target `net11.0-windows`.

## Not covered

- **Real HEIF and RAW files.** The codecs are present but no sample files were decoded. Pass paths
  as arguments to try them: `dotnet run -c Release -- photo.heic photo.rw2`.
- **Embedded RAW previews.** `GetPreview` is wired up but untested on a real RAW; the synthetic JPEG
  has none.
- EXIF orientation, colour profiles, and decoding on several threads at once.
