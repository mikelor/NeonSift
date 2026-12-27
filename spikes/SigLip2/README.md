# Spike #26 — Embedding model: SigLIP2 on the NPU

**Question.** Which embedding model does NeonSift ship, can it be redistributed, and does it
run on the Hexagon NPU from a Native AOT executable with useful speed and accuracy?

**Answer.** SigLIP2 base patch16-224 from Qualcomm AI Hub. It is Apache-2.0, runs entirely on
the NPU with CPU fallback disabled, and embeds an image in 3 to 4 ms. The surprise is that the
**float export runs on the NPU too**, almost as fast as the quantized one and noticeably closer
to the CPU reference, so one set of model files can serve every backend.

Measured on a Snapdragon X2 Elite (X2E78100), Windows 11 build 28120, on mains power,
ONNX Runtime 1.32.0 with `Qualcomm.ML.OnnxRuntime.QNN` 2.9.0, `htp_performance_mode=burst`.
JIT and Native AOT gave the same results; the AOT publish had zero warnings (4.3 MB exe,
tokenizer included).

## The model

| | |
|---|---|
| Source | `qai-hub-models fetch siglip2 -r onnx -p float` (and `-p w8a16`) |
| Upstream | `google/siglip2-base-patch16-224`, Apache-2.0 |
| Image input | `image` `[1,3,224,224]`, RGB, 0..1. Mean/std normalisation is inside the graph |
| Text input | `input_ids` `[1,64]` int32 |
| Output | 768-d, already L2-normalised |
| Quantized I/O | uint16 in and out; scale and zero point are in `metadata.json` |
| Batch | Fixed at 1 |

Files on disk (weights live in a `.data` file beside each `.onnx`):

| | Image encoder | Text encoder |
|---|---|---|
| float | 353 MB | 1,078 MB |
| w8a16 | 353 MB | 1,078 MB |

The w8a16 files are no smaller because they are QDQ graphs that still carry float weights;
the 8-bit weights only exist after QNN compiles them. The text encoder is large because of a
256,000-token embedding table (about 786 MB as FP32).

## Results

### Latency per item, batch 1

| | Image | Text |
|---|---|---|
| float, NPU | **3.8 ms** | **1.9 ms** |
| w8a16, NPU | 3.0–3.2 ms | 1.0 ms |
| float, CPU | 83–110 ms | 24–40 ms |
| w8a16, CPU | 56–66 ms | 21–27 ms |

Medians over 100 to 140 runs on the NPU, 40 to 56 on CPU, warm-up discarded. NPU timings were
tight (p90 within 5% of the median). CPU timings were noisy because eight sessions shared the
process, so treat them as rough. AI Hub's published NPU figures for this chip are 3.52 ms
(float) and 2.36 ms (w8a16) for the image encoder; ours are a little slower and include the
C# call overhead.

### Agreement with the float CPU reference

28 Windows wallpaper images; 20 short text prompts.

| | Cosine to reference (mean / min) | Same nearest neighbour | Top-5 overlap | Worst pairwise-similarity error |
|---|---|---|---|---|
| image float NPU | 0.9996 / 0.9989 | 28 / 28 | 99% | 0.008 |
| image w8a16 CPU | 0.9987 / 0.9977 | 27 / 28 | 99% | 0.018 |
| image w8a16 NPU | 0.9968 / 0.9950 | 25 / 28 | 96% | 0.027 |
| text float NPU | 0.9999 / 0.9998 | 19 / 20 | 97% | 0.006 |
| text w8a16 NPU | 0.9992 / 0.9912 | 19 / 20 | 95% | 0.025 |

Float on the NPU (which runs as FP16) is nearly indistinguishable from float on CPU. The
quantized model drifts three to four times further. This is a small sample; it shows the
direction, not a recall figure.

### Tokenizer and text-to-image search

SigLIP2 uses the Gemma SentencePiece tokenizer: lower-case the text, no start token, append
`<eos>` (id 1), pad with `<pad>` (id 0) to 64. `Microsoft.ML.Tokenizers` 3.0.0 loads the
repository's `tokenizer.model` (4 MB) directly and works under Native AOT:

```csharp
var tokenizer = SentencePieceTokenizer.Create(stream, false, true);
var ids = tokenizer.EncodeToIds(text.ToLowerInvariant(), addBeginningOfSentence: false, addEndOfSentence: true);
```

Five prompts, including accents, punctuation and repeated spaces, produced exactly the ids of
the Python `tokenizers` library reading the same repository's `tokenizer.json`.

Real queries against the 28 wallpapers, text and images both float on the NPU, return what a
person would expect. Checked by eye: "a desert with sand dunes" ranks the dunes image first
(0.114, next 0.068), "a sunset" the red-sky lake, "an abstract colourful shape" the colourful
ribbons, "a lake" the lake scenes. Prompts with nothing matching in the set ("a photo of a
dog", "a red sports car") top out near 0.03, against 0.09 to 0.16 for real matches. Raw
SigLIP cosine scores are low in absolute terms, so the similarity threshold must come from
the model manifest.

Ranking against an all-CPU float reference, over the 20 prompts:

| Text × images | Same top hit | Top-3 overlap |
|---|---|---|
| float NPU × float NPU | 17 / 20 | 97% |
| float CPU × float NPU | 16 / 20 | 95% |
| w8a16 NPU × w8a16 NPU | 17 / 20 | 85% |
| float CPU × w8a16 NPU | 17 / 20 | 87% |

The top hit changes mostly where the set holds near-duplicates (the same scene at different
times of day) or nothing relevant, so scores are almost tied. Top-3 overlap is the better
signal, and float holds up better than w8a16. An index built on the NPU can be queried with
text encoded on CPU.

### Session load and context cache

| | Plain load on NPU | First load, writing cache | Load from cache | Cache file |
|---|---|---|---|---|
| image float | 3.6–3.8 s | 3.6 s | 75–95 ms | 181 MB |
| text float | 4.2–5.3 s | 4.8 s | 155–180 ms | 541 MB |
| image w8a16 | 3.9–4.7 s | 4.2–4.4 s | 46–78 ms | 90 MB |
| text w8a16 | 4.7–5.3 s | 5.5 s | 130–164 ms | 459 MB |

Caching through the `ep.context_enable` / `ep.context_file_path` / `ep.context_embed_mode=0`
session options turns a 4 to 5 second start into well under 200 ms. Loading the cache logs
"compiled model is supported but suboptimal, consider recompiling" even though it was compiled
seconds earlier on the same machine; the cause is still unknown, and latency was not checked
separately for cache-loaded sessions.

`OrtModelCompilationOptions.CompileModel` **worked on the float image encoder** (3.7 s, loads in
165 ms) but **failed on the w8a16 one** with an NHWC layout-transformer error. So the Atlas
finding still holds for real quantized models, even though the tiny probe in spike #22
compiled. Use the session-option route; it works for both.

### Preprocessing

WIC decode, resize to 224×224 and conversion to CHW floats took a median of 24–36 ms per
wallpaper (mostly 4K JPEGs), single-threaded. That is about ten times the NPU inference time,
so ingestion will be bound by decoding, not by the model.

## Recommendations

1. **Adopt SigLIP2 base patch16-224.** Apache-2.0 weights; AI Hub's export tooling is BSD-3.
   No MobileCLIP export exists on AI Hub, and SigLIP2 is faster on this NPU than AI Hub's
   OpenAI CLIP ViT-B/16 (6.2 ms).
2. **Ship the float export as the one model for every backend**, NPU included. It costs under
   1 ms per image against w8a16, tracks the CPU reference much more closely, and halves what
   has to be downloaded and tested. Keep w8a16 as a manifest option for chips where FP16 on
   the NPU turns out slow.
3. **Download the model on first run** rather than putting 1.4 GB in the installer.
4. **Cache the compiled context** per model, keyed by model hash and QNN version, in the
   app's data folder (about 720 MB for the float pair).
5. **Embedding size is 768, not 512.** In-memory FP32 is 307 MB per 100k assets.
6. **Parallelise decoding**, and keep one NPU session fed from a queue.

## Not covered

- Recall on a real photo library. 28 wallpapers, many of them renders, is a smoke test.
- Resampling. The reference preprocessing uses bilinear resize; the harness used WIC's Fant
  filter. Results look right, but the engine should match the reference or measure the gap.
- Non-English queries (SigLIP2 is multilingual; only English was tried).
- Snapdragon X Elite (first generation), battery power, thermals, and power draw.
- Per-session memory. The harness peaked at 6.2–6.6 GB with all eight sessions loaded at once.
- Batching: the export is fixed at batch 1.

## Run

```
dotnet run -c Release -- [modelsDir] [imageDir ...]
dotnet publish -c Release     # Native AOT; run bin/Release/net11.0/win-arm64/publish/SigLip2.exe
```

Models are expected in the repository's Git-ignored `models/` folder, with `tokenizer.model`
from `google/siglip2-base-patch16-224` in `models/siglip2-tokenizer/`. `--quick` skips the
slow cache and compiler sections.
