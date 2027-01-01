# Spikes

Time-boxed investigations for Sprint 2. Each folder is a small standalone console project
that answers one question and records the answer in its README. They are not part of
`NeonSift.slnx` and do not inherit the repository's build settings.

| Spike | Issue | Question | Outcome |
|---|---|---|---|
| [AspireMaui](AspireMaui) | #25 | Does the Aspire MAUI integration work on .NET 11? | Yes on Windows and on an Android phone (via `adb reverse`); phone telemetry does not arrive |
| [Map](Map) | #177 | Can the Windows app have a map of its own, drawn without a web view? | Yes, with Native AOT: smooth with 100,000 made-up photos, tiles fetched by the engine |
| [QnnAot](QnnAot) | #22 | Does QNN on the Hexagon NPU work from Native AOT? | Yes. Use the explicit device API |
| [UnionJson](UnionJson) | #24 | Can a C# 15 union cross the API as source-generated JSON? | No. Use a closed record hierarchy |
| [SigLip2](SigLip2) | #26 | Which embedding model, and does it run on the NPU? | SigLIP2 (Apache-2.0); 3–4 ms per image; float export runs on the NPU |
| [WicAot](WicAot) | #21 | Can Native AOT decode and scale images through WIC? | Yes, through CsWin32 |
| [WinMlAot](WinMlAot) | #23 | Bundle QNN, or obtain it through Windows ML? | Both work; Windows ML is far smaller |
| [WinUi](WinUi) | | WinUI 3 instead of a web view for the Windows app? | Works with Native AOT; better grid and far less memory, at the price of a second UI |

Run any of them under the JIT with `dotnet run -c Release`, or as Native AOT with
`dotnet publish -c Release` and then the executable under `bin/Release/**/publish`.
