using System.Runtime.Versioning;

// The engine is Windows-only (volume identity and image decoding go through Windows APIs),
// and so are its tests. CI runs them on Windows runners.
[assembly: SupportedOSPlatform("windows10.0")]
