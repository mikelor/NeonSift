# Spike #23 — obtaining QNN through the Windows ML provider catalog

**Question:** should the engine bundle `Qualcomm.ML.OnnxRuntime.QNN`, or obtain the provider at run
time through Windows ML's `ExecutionProviderCatalog`? (Open decision 11.3.)

**Answer:** both work under Native AOT. Windows ML is recommended; the decision is the owner's.

Run on 2026-12-26: Snapdragon X2 Elite, Windows 10.0.28120, .NET SDK 11.0.101,
`Microsoft.Windows.AI.MachineLearning` 2.6.93, as an unpackaged console app. Results were the
same under the JIT and as a Native AOT executable. **Nothing was downloaded**: the spike only
registers providers already installed on the machine.

## Findings

- **It works from Native AOT with zero trim/AOT warnings**, including the WinRT projection.
- The catalog lists `QNNExecutionProvider` as *Certified*. `RegisterCertifiedAsync()` registered it,
  after which ONNX Runtime reported QNN devices for the NPU and the GPU, plus DirectML.
- The probe graph then ran on the NPU with CPU fallback disabled, using the same
  `AppendExecutionProvider(env, devices, options)` call as spike #22. **The backend code is the
  same for both acquisition routes**; only the registration step differs.
- **ONNX Runtime version:** Windows ML carries its own, 1.30.1, against 1.32.0 from NuGet.

## Size

| | Publish folder | Largest files |
|---|---|---|
| Bundled QNN (spike #22) | **340 MB** | `QnnHtpPrepare.dll` 194 MB, `QnnGpu.dll` 24 MB, `Genie.dll` 20 MB |
| Windows ML (this spike) | **68 MB** (47 MB without the `.pdb`) | `onnxruntime.dll` 25 MB, `DirectML.dll` 19 MB |

The bundled figure includes files the engine would not ship (Genie, `.lib`, `.so`, Azure
provider), so it can be trimmed, but `QnnHtpPrepare.dll` is required for compiling graphs.

## Trade-offs

| | Bundled package | Windows ML catalog |
|---|---|---|
| Installer size | Large | Small |
| Works offline on first run | Yes | Only if the provider is already installed |
| Provider and ORT versions | Pinned by us | Chosen by Windows; ORT trails NuGet |
| Other vendors (NVIDIA, Intel, AMD) | One package and code path each | Same catalog call |
| OS requirement | Windows 11 on ARM64 | Windows 11 24H2 or later |
| Extra dependency in the engine | None | WinRT projection, Windows TFM |

## Not covered

- **A machine without the provider installed.** Here it was already present (state `NotReady`
  before registration), so the download path, `EnsureReadyAsync()`, was deliberately not exercised.
- Whether a context cache compiled under one provider version loads under another after
  Windows updates the provider.
