# 3DMark Time Spy Graphics scores - sources and confidence

GPUScout bakes in the **Time Spy Graphics** score (the GPU sub-score - NOT the combined
"total" score and NOT Time Spy Extreme) for each of the 78 models. These are stock
desktop reference values rounded to the nearest 100, used for the $/1k pts value
ranking.

## How the values were established

1. Compiled from published reviews that report the graphics sub-score (TechPowerUp,
   Guru3D, KitGuru, LegitReviews, HotHardware and others) plus real 3DMark result data.
2. Cross-checked against calibration anchors verified during development:
   GTX 1060 6GB = 5,800 / RTX 3080 = 16,700 / RTX 4090 = 33,400 / RX 6800 XT = 15,800.
3. Sanity-checked for monotonic hierarchies (e.g. 2060 < 2070 < 2080 < 2080 Ti;
   RX 6600 < 6700 XT < 6800 < 6800 XT < 6900 XT) - any value that broke its hierarchy
   was re-verified.
4. Known tricky values were corrected during verification, e.g. RTX 3050 6GB (a much
   more cut-down chip than the 8GB - 4,800, not ~7,000) and Vega 64 (Vega scores
   disproportionately low in Time Spy vs its gaming performance - ~7,700).

## Confidence

- **High confidence** (multiple consistent review sources): all mainstream cards -
  GTX 10 series, GTX 16 series, RTX 20/30/40 mainline SKUs, RX 500/5000/6000/7000
  mainline SKUs.
- **Medium confidence** (rare SKUs, values consistent with family scaling, harder to
  find direct measurements): GT 1030, Titan X (Pascal), Titan Xp, Titan RTX, GTX 1630,
  RTX 3050 6GB (verified from real results), RTX 3060 8GB, RTX 3080 12GB, RTX 4060 Ti
  16GB, RX 570 4GB/8GB, RX Vega 56/64, Radeon VII, RX 5500 XT 4GB, RX 7600 XT.

## Caveats

- Factory-overclocked cards score 2-5% higher; used cards on mature drivers often score
  slightly differently from launch-day reviews. For price-to-performance ranking these
  deltas are noise.
- Time Spy Graphics is a DX12 1080p synthetic: it ranks raster performance well but
  ignores VRAM capacity effects, ray tracing and upscaling. The planned
  price-to-performance formula update (see README) will weigh multiple metrics.
- HBM2 memory "speed" is listed as effective Gbps per pin (1.6-2.0) which looks tiny
  next to GDDR6 - that's why the bandwidth column exists (Vega 64: 484 GB/s).

## Correcting a value

The scores live in `src/GPUScout/Core/Data/gpu_catalog.json` (`timeSpyGraphics`
per model). Edit the JSON (or the generator `scripts/make_catalog.py`, which also
validates), rebuild, done. The full table is below.

## Table

| Model | Time Spy Graphics | | Model | Time Spy Graphics |
|---|---|---|---|---|
| GT 1030 | 1600 | | RTX 3070 Ti | 14400 |
| GTX 1050 2GB | 3500 | | RTX 3080 10GB | 16700 |
| GTX 1050 Ti | 3900 | | RTX 3080 12GB | 17200 |
| GTX 1060 3GB | 5400 | | RTX 3080 Ti | 18200 |
| GTX 1060 6GB | 5800 | | RTX 3090 | 18400 |
| GTX 1070 | 8400 | | RTX 3090 Ti | 19600 |
| GTX 1070 Ti | 9300 | | RTX 4060 | 12900 |
| GTX 1080 | 9800 | | RTX 4060 Ti 8GB | 15500 |
| GTX 1080 Ti | 11300 | | RTX 4060 Ti 16GB | 15700 |
| Titan X (Pascal) | 10900 | | RTX 4070 | 18100 |
| Titan Xp | 11900 | | RTX 4070 Super | 20000 |
| GTX 1630 | 3400 | | RTX 4070 Ti | 21100 |
| GTX 1650 | 4600 | | RTX 4070 Ti Super | 22600 |
| GTX 1650 Super | 5800 | | RTX 4080 | 26400 |
| GTX 1660 | 6300 | | RTX 4080 Super | 27100 |
| GTX 1660 Super | 7000 | | RTX 4090 | 33400 |
| GTX 1660 Ti | 7300 | | RX 570 4GB | 3900 |
| RTX 2060 | 9100 | | RX 570 8GB | 4000 |
| RTX 2060 Super | 10200 | | RX 580 4GB | 4500 |
| RTX 2070 | 10200 | | RX 580 8GB | 4600 |
| RTX 2070 Super | 11100 | | RX 590 | 4900 |
| RTX 2080 | 11800 | | RX Vega 56 | 7100 |
| RTX 2080 Super | 12500 | | RX Vega 64 | 7700 |
| RTX 2080 Ti | 13900 | | Radeon VII | 10800 |
| Titan RTX | 14300 | | RX 5500 XT 4GB | 5100 |
| RTX 3050 8GB | 8600 | | RX 5500 XT 8GB | 5700 |
| RTX 3050 6GB | 4800 | | RX 5600 XT | 8000 |
| RTX 3060 8GB | 9300 | | RX 5700 | 9200 |
| RTX 3060 12GB | 10400 | | RX 5700 XT | 9700 |
| RTX 3060 Ti | 13100 | | RX 6400 | 5300 |
| RTX 3070 | 13400 | | RX 6500 XT | 5900 |
| RX 6600 | 9600 | | RX 6950 XT | 17200 |
| RX 6600 XT | 11000 | | RX 7600 | 12500 |
| RX 6650 XT | 11500 | | RX 7600 XT | 12700 |
| RX 6700 XT | 12800 | | RX 7700 XT | 16100 |
| RX 6750 XT | 13300 | | RX 7800 XT | 18900 |
| RX 6800 | 14500 | | RX 7900 GRE | 20100 |
| RX 6800 XT | 15800 | | RX 7900 XT | 23500 |
| RX 6900 XT | 16600 | | RX 7900 XTX | 27800 |
