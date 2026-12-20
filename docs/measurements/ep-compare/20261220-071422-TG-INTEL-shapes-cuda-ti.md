# Input shapes: cuda

- When: 2026-12-20 07:14
- Machine: TG-INTEL, 12th Gen Intel(R) Core(TM) i9-12900K, 24 threads, Microsoft Windows 10.0.26300
- Power: mains
- Asked for: NVIDIA GeForce RTX 5070 Ti (15,995 MiB, driver 32.0.16.2124)
- ONNX Runtime 1.30.0, PaddleOcrNet 2.2.1+dc8a5cbcbc54068d81eddb1d146fdd2dd1c03a2b
- Session created in 145 ms
- First call: 943.9 ms
- One width (8x3x48x640): mean 4.6 ms, median 4.5, p95 5.7
- Width changing at every call: mean 25.9 ms, median 26.4, p95 30.9
- The same widths, second time round: mean 26.1 ms, median 26.5, p95 31.9
- NVIDIA GeForce RTX 5070 Ti: busy 27% on average, peak 581 MiB dedicated and 76 MiB shared
- Intel(R) UHD Graphics 770: not used
