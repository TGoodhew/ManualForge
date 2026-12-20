# ep-compare

Runs the OCR models on different ONNX Runtime execution providers and reports how they compare, so that
#88 can choose how ManualForge uses AMD GPUs before anything under `src/` changes.

It isn't in `ManualForge.slnx`, the installer or the tests, and uses no ManualForge project. It reads with
PaddleOcrNet at ManualForge's settings: 300 dpi greyscale, the PP-OCRv5 mobile models, batch 8, drop score 0.30.

## Two builds

Each provider needs its own `onnxruntime.dll`, and a program can hold only one.

| Build | Providers | Runtime from |
|---|---|---|
| `WinML` (default) | `cpu`, `directml` | Windows ML (`Microsoft.Windows.AI.MachineLearning`) |
| `Nvidia` | `cpu`, `cuda`, `tensorrt` | the packages ManualForge ships |

```powershell
dotnet build tools/ep-compare -c Release                      # WinML
dotnet build tools/ep-compare -c Release -p:OrtBuild=Nvidia
```

The program is then `tools/ep-compare/bin/<build>/Release/net10.0-windows10.0.26100.0/win-x64/ep-compare.exe`.
CUDA and TensorRT need their DLLs on `PATH`; this tool doesn't look for them as ManualForge does.

## Using it

```powershell
ep-compare adapters                                  # the GPUs, and what Windows ML offers
ep-compare rasterise                                 # once: draws the 280 pages
ep-compare run --provider directml --in-flight 2     # reads them
ep-compare shapes --provider directml                # cost of a change of input width
ep-compare compare <a>\words.tsv <b>\words.tsv       # words that differ
```

It needs the test books in `_compare` and the models in `%LOCALAPPDATA%\ManualForge\models`. Everything it
writes goes under `_compare\ep-compare`, which git ignores, because the pages and words come from manuals.
Only `report.md` from a run is fit to commit.

- **The GPU:** `run` uses the one Windows ranks fastest, not adapter 0, which on the Framework 16 is the
  integrated 780M. `--adapter 780M` picks another. Each report says how busy every GPU was, from Windows'
  own counters, so it shows which one did the work.
- **Fallbacks:** PaddleOcrNet quietly reads on the CPU when a provider fails. Here that stops the run.
- **DirectML with more than one page in flight:** use `--sessions per-page`. With one shared session, both
  tries on the RX 7700S (two and three pages, 20 Dec 2026) ended in `887A0005`, GPU device suspended, and no report.
- **Pages in flight on 8 GB:** keep to one on the RX 7700S. Two, a session each, spilled 3.6 GB into system
  memory over the 280 pages and were no faster.
- **Sleep:** `run` doesn't keep the PC awake, and nothing is saved until it ends. The CPU took 50 minutes on
  the Framework 16, so stop the PC sleeping first.
- **Short runs:** `--limit 40` takes pages evenly from all six books. Compare it only with runs of the same limit.

## Results so far

The reports are in `docs/measurements/ep-compare/`, and [this comment on #88](https://github.com/TGoodhew/ManualForge/issues/88#issuecomment-7890960995) sums up the
runs of 20 December 2026, with the word comparisons and the GPU errors seen that day.

On the RTX 5070 Ti, CUDA read 73.4 pages a minute and TensorRT 168.5, against ManualForge's own 78.4 and 151.4.

## Not done yet

- **AMD's own provider (`AMDGPUExecutionProvider`).** Windows ML offers it, but it has to be downloaded, and
  PaddleOcrNet can only be asked for the providers it knows by name. It needs a change to the fork.
- **A long DirectML run on the RX 7700S.** The laptop blue-screened (`0x119`) about 11 minutes after two full
  runs on it, and the cause isn't known. #88 needs a long run without GPU errors before DirectML is chosen.
- **Accuracy.** CUDA reads about 2.6% of words differently from the CPU, and DirectML 0.1%. Neither has been
  checked against the ground-truth baselines.
- **ManualForge's own passes.** It also reads lone characters and splits tall stacks after PaddleOcrNet, and
  its figures include drawing the pages. Neither is here, so the figures won't match ManualForge's exactly.

## Windows ML and PaddleOcrNet

Windows ML's `Microsoft.ML.OnnxRuntime.dll` is labelled version 0.0.0.0. PaddleOcrNet asks for 1.30.0.0, and
.NET won't accept a lower version. The `WinML` build therefore takes that file from
`Microsoft.ML.OnnxRuntime.Managed` 1.30.0, and only the native `onnxruntime.dll` (1.30.1) from Windows ML.
