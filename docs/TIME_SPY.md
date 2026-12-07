# 3DMark Time Spy Graphics scores - sources and confidence

> **v3.3:** Time Spy is now one of the two inputs of the anchored GPU score
> (the sigmoid blend hands authority to 4K Steel Nomad as cards climb past the
> GTX 1080 Ti anchor). The score's design home is
> **[docs/PERF_SCORES.md](PERF_SCORES.md)**; this file stays as the provenance
> record for the Time Spy values themselves.

SLoP bakes in the **Time Spy Graphics** score (the GPU sub-score - NOT the combined
"total" score and NOT Time Spy Extreme) for each of the 78 models. The values feed
the GPU score and the raw Time Spy column on the Deal List.

## v1.3.0 - what changed and why

The v1.0-v1.2 catalogs carried estimated scores (rounded guesses "consistent with
family scaling"), and real-world testing showed them off by 25-45% on many cards
(GTX 1060 6GB was listed at 5,800 vs ~4,200 in reality; RTX 4070 at 18,100 vs ~17,600;
RTX 4090 at 33,400 vs ~35,500). v1.3.0 replaces every value with real measured data:

- **56 cards**: the average of **3DMark global Time Spy Graphics results** (single-GPU
  results only), compiled from 3dmark.com's public result database in July 2022.
  These are averages of thousands of real user runs - exactly the population this app
  ranks (real eBay cards on real systems), and they include factory-OC AIB cards, which
  review-bench FE samples understate.
- **Post-July-2022 cards** (RTX 40 series, RX 7000 series, RTX 3050 6GB, RTX 3060 8GB,
  Titan X / Xp / RTX, Radeon VII): consensus values cross-checked across at least two
  of the following: a fixed-bench Time Spy Graphics chart published by HWCooling
  (Oct 2024, 34 GPUs on one test system), 3DMark Time Spy **Extreme** global averages
  (Dec 2022, 60 GPUs - ratio-converted and bounded), owner-reported stock scores
  (r/overclocking, overclock.net, Newegg review Q&A), and shader-throughput scaling
  against verified siblings (clock x shader count - catches bad sources; e.g. it flags
  "4070 = 21k" claims as impossible given 4060 Ti = 13.3k on the same architecture).

## Verification anchors

The dataset is internally consistent with well-known relative performance:

- GTX 1060 6GB (4,204) vs RX 580 (4,344): the classic "580 slightly ahead" - correct.
- RTX 3060 12GB (8,761) vs RTX 2060 Super (8,804): known dead heat - correct.
- RTX 3070 (13,703) vs RTX 2080 Ti (14,623): 3070 within a few % - correct.
- RX 6800 XT (19,003) vs RTX 3080 (17,670): RDNA2 overperforms in Time Spy vs games -
  matches every review that reports both.
- RTX 4070 (17,600) vs RTX 3080 (17,670): equal throughput (14.6 vs 14.9 TF) and
  equal Time Spy scores on HWCooling's bench - correct.
- GTX 1050 2GB (1,728) below GTX 1050 Ti (2,357): Time Spy punishes 2GB VRAM - this is
  real user data, not an error.

## Confidence

- **High**: every card with a 3DMark global average (56 cards), plus RTX 4090 / 4080 /
  4070 Ti / RX 7900 XTX / XT (multiple independent owner + bench sources agree within ~3%).
- **Medium** (single strong source + ratio-consistent): RTX 4060 Ti 16GB, RTX 4070
  Super, RTX 4070 Ti Super, RTX 4080 Super, RX 7600 XT, RX 7900 GRE, RTX 3050 6GB,
  RTX 3060 8GB, Titan X (Pascal), Titan Xp, Titan RTX, Radeon VII.

## Caveats

- 3DMark averages drift a few % over time as drivers and the result population change;
  values are rounded to reflect that precision.
- Time Spy Graphics is a DX12 1440p-internal synthetic: it ranks raster performance
  well but ignores VRAM capacity effects, ray tracing and upscaling.
- HBM2 memory "speed" is listed as effective Gbps per pin (1.6-2.0), which looks tiny
  next to GDDR6 - that's why the bandwidth column exists (Vega 64: 484 GB/s).

## Per-model table (v1.3.0)

| Model | TS Graphics | Source |
|---|---|---|
| GeForce GT 1030 | 1,088 | 3DMark avg |
| GeForce GTX 1050 2GB | 1,728 | 3DMark avg |
| GeForce GTX 1050 Ti | 2,357 | 3DMark avg |
| GeForce GTX 1060 3GB | 3,870 | 3DMark avg |
| GeForce GTX 1060 6GB | 4,204 | 3DMark avg |
| GeForce GTX 1070 | 6,080 | 3DMark avg |
| GeForce GTX 1070 Ti | 6,847 | 3DMark avg |
| GeForce GTX 1080 | 7,567 | 3DMark avg |
| GeForce GTX 1080 Ti | 9,965 | 3DMark avg |
| Titan X (Maxwell) | 5,900 | consensus (stock HWBOT runs ~6.2k, GTX 1070 +3-8% with 1070 measured 6,080) |
| Titan Xp / Titan X Pascal | 10,500 | consensus (reviews + 1080 Ti scaling; Pascal Titan X is the same family, ~3% apart) |
| GeForce GTX 1630 | 2,091 | 3DMark avg |
| GeForce GTX 1650 | 3,543 | 3DMark avg |
| GeForce GTX 1650 Super | 4,702 | 3DMark avg |
| GeForce GTX 1660 | 5,457 | 3DMark avg |
| GeForce GTX 1660 Super | 6,094 | 3DMark avg |
| GeForce GTX 1660 Ti | 6,383 | 3DMark avg |
| GeForce RTX 2060 | 7,613 | 3DMark avg |
| GeForce RTX 2060 Super | 8,804 | 3DMark avg |
| GeForce RTX 2070 | 9,132 | 3DMark avg |
| GeForce RTX 2070 Super | 10,186 | 3DMark avg |
| GeForce RTX 2080 | 11,095 | 3DMark avg |
| GeForce RTX 2080 Super | 11,632 | 3DMark avg |
| GeForce RTX 2080 Ti | 14,623 | 3DMark avg |
| Titan RTX | 14,300 | consensus (stock reviews ~13.9-14.3k) |
| GeForce RTX 3050 8GB | 6,213 | 3DMark avg |
| GeForce RTX 3050 6GB | 4,400 | consensus (8GB avg -30% for cut cores/bus) |
| GeForce RTX 3060 8GB | 8,000 | consensus (12GB avg -9% for 240 GB/s bus) |
| GeForce RTX 3060 12GB | 8,761 | 3DMark avg |
| GeForce RTX 3060 Ti | 11,793 | 3DMark avg |
| GeForce RTX 3070 | 13,703 | 3DMark avg |
| GeForce RTX 3070 Ti | 14,845 | 3DMark avg |
| GeForce RTX 3080 10GB | 17,670 | 3DMark avg |
| GeForce RTX 3080 12GB | 18,591 | 3DMark avg |
| GeForce RTX 3080 Ti | 19,613 | 3DMark avg |
| GeForce RTX 3090 | 19,922 | 3DMark avg |
| GeForce RTX 3090 Ti | 21,810 | 3DMark avg |
| GeForce RTX 4060 | 10,600 | HWCooling bench + owner reports |
| GeForce RTX 4060 Ti 8GB | 13,300 | HWCooling bench + Newegg-verified owner score |
| GeForce RTX 4060 Ti 16GB | 13,400 | 8GB + ~1% (reviews) |
| GeForce RTX 4070 | 17,600 | HWCooling bench (matches 3080 avg; spec-consistent) |
| GeForce RTX 4070 Super | 21,300 | Newegg 7900X run + HWCooling bench |
| GeForce RTX 4070 Ti | 22,500 | owner score 22,478 ("spot on with review sites") |
| GeForce RTX 4070 Ti Super | 24,000 | HWCooling bench (+6.5% over 4070 Ti) |
| GeForce RTX 4080 | 28,200 | HWCooling bench + owner reports (28-29k) |
| GeForce RTX 4080 Super | 28,900 | HWCooling bench + 4080 +2.5% (reviews) |
| GeForce RTX 4090 | 35,500 | owner consensus "stock 35-36k graphics" |
| Radeon RX 570 4GB/8GB | 3,846 | 3DMark avg |
| Radeon RX 580 4GB/8GB | 4,344 | 3DMark avg |
| Radeon RX 590 | 4,777 | 3DMark avg |
| Radeon RX Vega 56 | 6,766 | 3DMark avg |
| Radeon RX Vega 64 | 7,352 | 3DMark avg |
| Radeon VII | 10,600 | consensus (stock reviews 10.3-10.7k) |
| Radeon RX 5500 XT 4/8GB | 4,856 | 3DMark avg |
| Radeon RX 5600 XT | 7,580 | 3DMark avg |
| Radeon RX 5700 | 8,310 | 3DMark avg |
| Radeon RX 5700 XT | 9,394 | 3DMark avg |
| Radeon RX 6400 | 3,602 | 3DMark avg |
| Radeon RX 6500 XT | 4,967 | 3DMark avg |
| Radeon RX 6600 | 8,150 | 3DMark avg |
| Radeon RX 6600 XT | 9,717 | 3DMark avg |
| Radeon RX 6650 XT | 9,983 | 3DMark avg |
| Radeon RX 6700 XT | 12,753 | 3DMark avg |
| Radeon RX 6750 XT | 13,535 | 3DMark avg |
| Radeon RX 6800 | 15,647 | 3DMark avg |
| Radeon RX 6800 XT | 19,003 | 3DMark avg |
| Radeon RX 6900 XT | 20,416 | 3DMark avg |
| Radeon RX 6950 XT | 21,770 | 3DMark avg |
| Radeon RX 7600 | 10,800 | reviews ~10.7-11k (6650 XT avg +8%) |
| Radeon RX 7600 XT | 11,200 | 7600 +3-4% (faster memory) |
| Radeon RX 7700 XT | 17,600 | HWCooling bench + reviews |
| Radeon RX 7800 XT | 19,300 | reviews ~19-19.5k |
| Radeon RX 7900 GRE | 20,400 | reviews (between 7800 XT and 7900 XT) |
| Radeon RX 7900 XT | 24,700 | owner stock reports + TSE ratio |
| Radeon RX 7900 XTX | 28,300 | owner consensus "stock 28-29k" |

## v7.2 additions (RTX 50, RX 9000, Intel Arc)

The 20 models added in v7.2 use **review-derived Time Spy graphics estimates**,
not UL medians: the cards are too new for a stable published median, and the
app only needs a sane relative ordering for the build wizard's pairing and the
Deals page's score-per-dollar sort. The values in `gpu_catalog.json` are:

| Model | Time Spy graphics (est.) |
| --- | --- |
| RTX 5050 | 10,800 |
| RTX 5060 | 14,800 |
| RTX 5060 Ti 8GB / 16GB | 17,500 / 17,800 |
| RTX 5070 | 21,500 |
| RTX 5070 Ti | 25,500 |
| RTX 5080 | 29,500 |
| RTX 5090 | 39,000 |
| RX 9060 XT 8GB / 16GB | 15,200 / 15,500 |
| RX 9070 GRE | 21,000 |
| RX 9070 | 23,500 |
| RX 9070 XT | 26,000 |
| Arc A380 | 4,600 |
| Arc A580 | 9,200 |
| Arc A750 | 10,800 |
| Arc A770 8GB / 16GB | 11,800 / 12,000 |
| Arc B570 | 10,800 |
| Arc B580 | 12,200 |

Steel Nomad is left at 0 for these models, which makes `PerfScores.GpuScore`
fall back to Time Spy alone (the documented zero-trap guard). Replace the
estimates with measured medians as they become available; the catalog is the
only place that needs editing.
