# Third-party notices

NeonSift is published under the licence in [LICENSE](LICENSE). The Windows app and its
engine are built with, and carry, the software below. Each entry names the licence its
publisher states for the version NeonSift uses; the versions are in
[Directory.Packages.props](Directory.Packages.props) and the full licence texts are in
each package. If you find something missing or wrong here, please open an issue.

## Shipped in the Windows app

| Software | Publisher | Licence |
|---|---|---|
| .NET runtime, ASP.NET Core, `Microsoft.Extensions.*`, `System.IO.Hashing`, `System.Numerics.Tensors` | Microsoft and the .NET Foundation | MIT |
| .NET MAUI and the Blazor web view (`Microsoft.Maui.Controls`, `Microsoft.AspNetCore.Components.WebView.Maui`) | Microsoft | MIT |
| Windows App SDK (carried by the app so nothing has to be installed first) | Microsoft | Microsoft Software License Terms for the Windows App SDK |
| `Microsoft.Data.Sqlite` | Microsoft | MIT |
| SQLitePCLRaw and its `e_sqlite3` build of SQLite | Eric Sink and contributors; SQLite authors | Apache 2.0; SQLite itself is in the public domain |
| ONNX Runtime (`Microsoft.ML.OnnxRuntime`) | Microsoft | MIT |
| QNN execution provider for ONNX Runtime (`Qualcomm.ML.OnnxRuntime.QNN`) | Qualcomm and Microsoft | MIT for the provider |
| Qualcomm AI Runtime libraries inside that package (`QnnHtp*.dll`, `QnnSystem.dll`, and the files beside them) | Qualcomm Technologies, Inc. | Qualcomm AI Stack License. Proprietary; distributed here in object code as part of NeonSift, as that licence allows, and not on their own. The licence is in the app folder as `Qualcomm_LICENSE.pdf` |
| `Microsoft.ML.Tokenizers` | Microsoft | MIT |
| OpenTelemetry for .NET | OpenTelemetry authors | Apache 2.0 |
| `Net.Codecrete.QrCodeGenerator` (draws the pairing code) | Manuel Bleichenbacher, after Project Nayuki | MIT |

## Not shipped: the search model

NeonSift neither contains nor downloads the search model. A person adds it by hand (see
the [user guide](docs/USER_GUIDE.md#search-and-the-search-model)):

| Files | From | Licence |
|---|---|---|
| SigLIP2 base patch16-224, ONNX export | Google (the model); Qualcomm AI Hub (the export) | Apache 2.0 for the model; Qualcomm AI Hub's terms for the export |
| `tokenizer.model` | `google/siglip2-base-patch16-224` on Hugging Face | Apache 2.0 |

## Used to build and test only

Aspire, BenchmarkDotNet, bUnit, xunit.v3, `Microsoft.AspNetCore.Mvc.Testing`,
`Microsoft.Windows.CsWin32` and YamlDotNet (all MIT or Apache 2.0), and the WiX Toolset
build tools 5.0.2 (Microsoft Reciprocal License), which make the installer and are not
part of what it installs.
