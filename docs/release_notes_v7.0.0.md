# v7.0.0 - built-in llama.cpp: the AI downloads and runs itself

## The AI stack is now built in

v6.4 added an optional local-AI reviewer that talked to any OpenAI-compatible
endpoint, which meant installing Ollama or LM Studio and picking a model before
the feature did anything. v7.0 removes that setup: the app downloads the
**llama.cpp CPU runtime** and two pinned GGUF models, checks every byte against a
SHA-256 hash, and runs the models on `127.0.0.1`.

- **One click.** Settings -> AI listing review -> **Enable AI review** (the
  built-in engine is the default) -> **Save AI settings** starts the download.
  A **Download AI models** button does the same on demand.
- **Resumable and verified.** Downloads continue from a `.part` file after an
  interruption. A size or SHA-256 mismatch deletes the file and fetches it
  again; a bad file is never used.
- **Small release, small install.** The app zip carries no AI weight. A
  text-only install is about 1.1 GB; the optional vision pair adds 2.7 GB.
- **Nothing leaves your network.** Both servers bind to 127.0.0.1 on a free
  port with a random per-run API key, the web UI is disabled, and the models run
  on your own CPU.

## Models chosen for this job

**Text: Qwen2.5 1.5B Instruct (Q4_K_M, 1.1 GB).** Measured on eight title cases
- a working card, an accessory, the wrong capacity, a for-parts board, a bundle,
a broken card, a laptop charger - it scored **8/8** with the strict prompt. The
0.5B model scored 4/8 and answered with unrelated placeholder-image reasons, so
it was rejected. llama.cpp turns the verdict JSON schema into a grammar, so the
model cannot answer with prose.

**Vision: Qwen2.5-VL 3B Instruct (Q4_K_M + mmproj Q8, 2.7 GB).** Small vision
models are unreliable at a free-form "is this a placeholder?" question. The
vision server instead forces a two-way choice: **A** = a photograph of a
physical item, **B** = a graphic, logo, "image not available" card or studio
render. The 2B Qwen2-VL and the 500M SmolVLM both misread real photographs as
placeholders in testing and were rejected.

The image result is still **annotation only**: a stock or missing image never
rejects a listing. The rule engine's verdict always stands.

## What else changed

- **Settings** has a built-in/custom engine toggle, a download progress bar,
  live status text, and a **Test connection** button that starts the local
  server when needed.
- **Startup** brings the text server up in the background if the models are
  already on disk. A missing model is never downloaded silently at startup; the
  download is a Settings action (or automatic the first time you enable the AI).
- **Shutdown** kills both llama-server processes with their process trees.
- **Custom endpoints still work.** Untick **Built-in llama.cpp** to keep using
  Ollama, LM Studio or a remote llama.cpp server. Existing custom-endpoint users
  should untick the built-in box once after upgrading.
- **Linux/web ready.** `SLoP.Core.Ai` uses only cross-platform APIs
  (`HttpClient`, zip/tar, `Process`), takes an `SLOP_AI_DIR` override, and can
  be reused by a future website backend. The Linux x64 CPU build is pinned
  alongside the Windows one.

## Files and paths

| Platform | AI folder |
| --- | --- |
| Windows | `%APPDATA%\SLoP\ai` |
| Linux | `~/.config/SLoP/ai` (or `$SLOP_AI_DIR`) |

```
ai/
  models/          qwen2.5-1.5b-instruct-q4_k_m.gguf
                   Qwen2.5-VL-3B-Instruct-Q4_K_M.gguf
                   mmproj-Qwen2.5-VL-3B-Instruct-Q8_0.gguf
  runtime/b13034/  llama-server + shared libraries + .ok
  logs/            llama-text.log, llama-vision.log
```

Full details, offline installation and troubleshooting:
**[docs/AI.md](https://github.com/diiiamondmaster/SLoP/blob/main/docs/AI.md)**.
