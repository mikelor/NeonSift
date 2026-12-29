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
| Windows ML runtime (`Microsoft.Windows.AI.MachineLearning`), which carries ONNX Runtime | Microsoft | Microsoft Software License Terms for the Windows ML Runtime. Proprietary. The terms are in the app folder as `WindowsML_LICENSE.txt`, and the notices for what the runtime itself is built from (ONNX Runtime is MIT) as `WindowsML_ThirdPartyNotices.txt` |
| `Microsoft.ML.Tokenizers` | Microsoft | MIT |
| OpenTelemetry for .NET | OpenTelemetry authors | Apache 2.0 |
| `Net.Codecrete.QrCodeGenerator` (draws the pairing code) | Manuel Bleichenbacher, after Project Nayuki | MIT |

## Not shipped: the Snapdragon NPU's software

NeonSift does not contain Qualcomm's software for the NPU. On a Snapdragon PC the
**Engine** screen offers to set the NPU up and says where Qualcomm's licence is; only
when the person at the computer chooses to does NeonSift ask Windows to install it, and
that choice is their agreement to use it under Qualcomm's licence. Windows downloads it
from Microsoft, keeps one copy for every app on the machine and updates it.

| Software | From | Licence |
|---|---|---|
| QNN execution provider (`QNNExecutionProvider`) and the Qualcomm AI Runtime libraries with it | Qualcomm Technologies, Inc., delivered by Windows ML's provider catalog | Qualcomm's own licence. Proprietary. Microsoft's [Windows ML third-party notices](https://learn.microsoft.com/windows/ai/new-windows-ml/third-party-notices) say where its text is: the LICENSE.pdf inside Qualcomm's Neural Processing SDK download |

## Not shipped: the search model

NeonSift does not contain the search model. The engine downloads it when the person at
the computer asks for it on the Engine screen, which names the model, its licence and
where it comes from first; or a person adds it by hand (see the
[user guide](docs/USER_GUIDE.md#search-and-the-search-model)):

| Files | From | Licence |
|---|---|---|
| SigLIP2 base patch16-224, ONNX export (`siglip2-onnx-float.zip`, release v0.70.0) | Google (the model); Qualcomm AI Hub (the export), from its public storage | Apache 2.0 for the model. [Qualcomm AI Hub's page for it](https://aihub.qualcomm.com/models/siglip2) lists the same licence and states no separate terms for the export |
| `tokenizer.model` | `google/siglip2-base-patch16-224` on Hugging Face | Apache 2.0 |

## Used to build and test only

Aspire, BenchmarkDotNet, bUnit, xunit.v3, `Microsoft.AspNetCore.Mvc.Testing`,
`Microsoft.Windows.CsWin32` and YamlDotNet (all MIT or Apache 2.0), and the WiX Toolset
build tools 5.0.2 (Microsoft Reciprocal License), which make the installer and are not
part of what it installs.
