<p align="center">
  <img height="150" alt="Cotabby logo" src="docs/images/logo.png" />
</p>

<h1 align="center">Cotabby for Windows</h1>

<p align="center"><em>Open-source, local-first AI autocomplete for Windows.</em></p>

<p align="center">
  <a href="LICENSE"><img alt="License AGPL v3" src="https://img.shields.io/badge/license-AGPL--3.0-blue.svg" /></a>
  <img alt="C#" src="https://img.shields.io/badge/C%23-.NET%209-512BD4?logo=dotnet&amp;logoColor=white" />
  <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-lightgrey" />
</p>

<p align="center">
  <sub>Version 0.9.5. Maintained fork of <a href="https://github.com/Msde-7/cotabby-windows">Msde-7/cotabby-windows</a> (synced through <code>7765dfa</code>), a native Windows port of <a href="https://github.com/FuJacob/cotabby">Cotabby</a> for macOS (upstream <code>0a7bf97</code>).</sub>
</p>

---

**Works alone or with Retype.** Cotabby fixes typos & switches the Hebrew / English layout by itself. If you also run [Retype](https://github.com/pupontech/retype), Cotabby leaves both jobs to it & only shows suggestions, so no word is fixed twice. Both fix a word at the space while you keep typing. Retype also switches layout mid-word & holds Enter until the last word is checked; Cotabby doesn't.

## Improvements Over Upstream

This fork tracks [`Msde-7/cotabby-windows`](https://github.com/Msde-7/cotabby-windows) (`7765dfa`) and [`FuJacob/cotabby`](https://github.com/FuJacob/cotabby) (`0a7bf97`) and adds:

- **Faster Local Suggestions (`v0.9.5`) with full context preserved:** Opt-in under **Settings → Engine & Model → Faster Local Suggestions** for private loopback or LAN servers (public endpoints are untouched and never probed).
  - **Native Ollama `/api/generate` raw path:** Detects local Ollama once via `/api/version` and streams with `raw: true`, `keep_alive: -1`, greedy decoding (`temperature: 0`, `top_k: 1`, `repeat_penalty: 1.0`), stop sequences, and trailing-space BPE handling—eliminating KV/SSM cache rollbacks caused by chat turn suffixes while keeping the full 14,000-character context window.
  - **Focus prompt prewarming:** Evaluates newly focused documents ahead of the first keystroke (`num_predict: 1`) so the first suggestion starts warm.
  - **Live typing lookahead, zero-stall first-word streaming, and TTFT debounce:** Keeps predictions alive while you type along (`PredictAheadWhileTyping`), stops the partial throttle from stalling the first complete word, paces debouncing by time-to-first-text (`0–10 ms` on fast servers), and skips speculative offer-time prefetches that would evict Ollama's active cache slot.
  - **Measured impact** (Ollama `qwen3.8:9b` over WARP on a 6K-character document, full context kept): cold first suggestion **1,393 ms → 213 ms** (**6.5× faster**, **7.0×** with instant display), warm keystroke **544 ms → 169 ms** (**3.2× faster**, **3.8×** with instant display), and **0 ms** when typing through predicted words or accepting continuations.
- **Offline English & Hebrew typo correction and layout switching:** Embedded Rust Retype v0.3.9 FFI engine with immediate space-triggered fixes, automatic Hebrew/English layout switching (including short preceding words), single-undoable Windows 11 Notepad replacements, and automatic hand-off when the standalone [Retype](https://github.com/pupontech/retype) app is running.
- **Additional compact local models & prebuilt releases:** Adds SmolLM2 135M/360M, Granite 4.0 350M, and Qwen 2.5 0.5B alongside self-contained Windows x64 ZIPs on [GitHub Releases](https://github.com/pupontech/cotabby-windows/releases).

## What It Does

Cotabby brings AI autocomplete to almost any text field on your PC. As you type, a gray suggestion appears right after your cursor. Press `Tab` to take it one word at a time, or just keep typing and it gets out of the way.

By default a small model runs on your own machine, so there is no account to create and nothing is sent anywhere. If you would rather use a server you run yourself, or a hosted one, an optional OpenAI-compatible engine can connect to it.

<p align="center">
  <img width="720" alt="Settings home" src="docs/images/settings-home.png" />
</p>

## Features

- **Ghost-text autocomplete** in any field that Windows UI Automation can read. Notepad, browsers, Slack, Outlook, VS Code and most other apps work.
- **Emoji autocomplete.** Type `:wave` and pick an emoji with `Tab`, the arrow keys or a closing colon.
- **Inline macros.** Type `/` for quick math, unit and currency conversion, dates and random values.
- **Offline typo correction.** Typo fixes come from the embedded Rust Retype engine & its built-in list of common misspellings such as `definately` & `recieve`. Nothing leaves your PC. Cotabby checks a word once you finish it with a space, from the keys you typed, so it doesn't wait for a pause; it doesn't fix mid-word. It can fix the word by itself, or show the fix in green for you to apply with one keypress.
- **Hebrew / English layout switching.** A word typed in the wrong layout is replaced after the space, & the Windows keyboard layout switches with it. Up to two short words (three letters or fewer) typed in the wrong layout right before it are replaced too: `fi akuo ` on the English layout becomes `כן שלום `. While the separate Retype app is running, Cotabby makes no typo fixes or layout switches & says so in the tray menu & in **Settings > Writing**. Suggestions carry on, & Cotabby corrects again within about a second of Retype closing.
- **Prediction controls.** Choose how long suggestions are, whether they may finish a word you have started, and whether they may run onto the next line.
- **Optional context.** Your name, your languages, a few notes about you, the app you are in, text you just copied and the text on screen around the field can each shape a suggestion, and each has its own switch.
- **Streaming and input methods.** You can watch a suggestion appear word by word while it generates. Cotabby holds back while a Japanese, Chinese or Korean input method is composing.
- **A suggestion that comes back.** Backspace over a typo, or retype what was suggested, and the earlier suggestion returns at once without asking the model again.
- **Rebindable shortcuts** with per-app overrides, a double tap to accept everything, and a global on/off key. `Tab` can be left alone in one-line fields, so it still moves through a form.
- **Pause when you want.** Pause for a while from the tray, turn Cotabby off in particular apps, or have battery saver or Energy Saver pause it.

<div align="center">

|  |  |
|:---:|:---:|
| <img src="docs/images/settings-writing.png" alt="Writing settings" width="400" /> | <img src="docs/images/settings-appearance.png" alt="Appearance settings" width="400" /> |
| <img src="docs/images/settings-shortcuts.png" alt="Shortcut settings" width="400" /> | <img src="docs/images/settings-engine.png" alt="Engine settings" width="400" /> |

</div>

<p align="center">
  <img height="260" alt="First-run setup" src="docs/images/welcome.png" />
  &nbsp;&nbsp;
  <img height="110" alt="Emoji picker" src="docs/images/emoji-picker.png" />
</p>

## Privacy

Privacy is the whole point, so the default engine keeps everything on your PC.

- The local engine runs entirely on your machine.
- The optional OpenAI-compatible engine sends a bounded request only to the endpoint you set up, and only after you press Connect for that server. That endpoint can be on this PC, on your local network, or a public HTTPS service. Text after your cursor is never sent to it.
- There are no analytics, no telemetry and no crash reports.
- Screen context reads the window around the field with the Windows OCR engine on your PC. The pixels are thrown away once they are read, and nothing is saved. With an endpoint selected, only a short excerpt from just above the field is sent. Cotabby keeps its own suggestion out of screen capture, so it never reads itself back, and while screen context is on the suggestion also stays out of screenshots and screen shares.
- Text that a password manager marks as private when you copy it is never used as context, and passwords, keys and tokens Cotabby recognizes in other copied text are removed first. When Cotabby pastes a long suggestion for you, it puts your clipboard back the way it was.
- Cotabby stays out of password fields, sign-in, verification, API key and recovery phrase fields, web search boxes, and terminals. It recognizes password fields labelled in more than twenty languages.
- A normal install never writes what you type to disk. The log keeps timings and counts. Verbose logging that includes text is something you turn on yourself with the `COTABBY_DEBUG_LOG=1` environment variable.
- While Cotabby is turned off or paused, it stops watching which field has focus.
- Apart from a configured endpoint, the network is only used to download models.

## Engines

Pick the engine in Settings, under Engine & Model.

- **Local model.** A small model you download once and run on your PC through [llama.cpp](https://github.com/ggerganov/llama.cpp). It uses your GPU through Vulkan when there is one, and falls back to the CPU when the GPU cannot hold the model.
- **OpenAI-compatible.** A completion or chat endpoint you set up, such as a local Ollama server, another machine on your network, or a public HTTPS service. The API key is stored encrypted for your Windows account.

For a server on this PC or your local network, **Engine & Model → Faster Local Suggestions** keeps full document context while using native Ollama `/api/generate` raw prefix caching with greedy decoding (when Ollama is detected), focus prompt prewarming, live typing lookahead, zero-stall first-word streaming, and time-to-first-text adaptive debouncing without speculative offer prefetch contention. The option is off by default and has no effect on public endpoints or the built-in local model.

| Model            | Size    | Good for                                                 |
| ---------------- | ------- | -------------------------------------------------------- |
| SmolLM2 135M     | ~138 MB | Tiniest dense base, instant on low-end CPUs and iGPUs    |
| Granite 4.0 350M | ~279 MB | Ultra-light IBM dense base with full KV prefix reuse     |
| SmolLM2 360M     | ~350 MB | Very small dense base, fast on CPU and integrated GPUs   |
| Qwen 2.5 0.5B    | ~379 MB | Compact dense base with strong quality and prefix reuse  |
| Cotabby Nano     | ~0.6 GB | Older or low-memory PCs                                  |
| Cotabby Mini     | ~1.3 GB | A solid everyday balance, and the default                |
| Cotabby Base     | ~3.9 GB | Higher-quality suggestions                               |
| Cotabby Pro      | ~5.3 GB | The best quality, with 16 GB of memory                   |

Cotabby can also switch between two local models depending on whether the PC is plugged in.

<details>
<summary><strong>Advanced</strong> model files, your own models, and how generation works</summary>

<br />

The local engine runs GGUF *base* models. Rather than prompting an instruction-tuned chat model, Cotabby treats the model as a plain text continuer and conditions it on your name, your languages and the context around the cursor. These are the same files the macOS app uses, and each download is checked against a known SHA-256 hash.

| Model              | File                               | Source |
| ------------------ | ---------------------------------- | ------ |
| `smollm2-135m`     | `SmolLM2-135M.Q8_0.gguf`           | [Hugging Face](https://huggingface.co/mradermacher/SmolLM2-135M-GGUF) |
| `granite-4.0-350m` | `granite-4.0-350m-base-Q6_K.gguf`  | [Hugging Face](https://huggingface.co/ibm-granite/granite-4.0-350m-base-GGUF) |
| `smollm2-360m`     | `SmolLM2-360M.Q6_K.gguf`           | [Hugging Face](https://huggingface.co/mradermacher/SmolLM2-360M-GGUF) |
| `qwen-2.5-0.5b`    | `Qwen2.5-0.5B.Q4_K_M.gguf`         | [Hugging Face](https://huggingface.co/mradermacher/Qwen2.5-0.5B-GGUF) |
| `tabby-2-nano`     | `Qwen3.5-0.8B-Base.i1-Q6_K.gguf`   | [Hugging Face](https://huggingface.co/mradermacher/Qwen3.5-0.8B-Base-i1-GGUF) |
| `tabby-2-mini`     | `Qwen3.5-2B-Base.i1-Q4_K_M.gguf`   | [Hugging Face](https://huggingface.co/mradermacher/Qwen3.5-2B-Base-i1-GGUF) |
| `tabby-2-base`     | `gemma-4-E2B.i1-Q6_K.gguf`         | [Hugging Face](https://huggingface.co/mradermacher/gemma-4-E2B-i1-GGUF) |
| `tabby-2-pro`      | `gemma-4-E4B.i1-Q4_K_M.gguf`       | [Hugging Face](https://huggingface.co/mradermacher/gemma-4-E4B-i1-GGUF) |

Between keystrokes the model keeps the start of the prompt it has already read, so each new letter only costs the few tokens that changed. The Qwen models mix attention with a recurrent memory that cannot simply be rewound, so for them Cotabby saves a small checkpoint near the end of the prompt and restores it, the way upstream does. In a long document the prompt window moves in larger steps rather than one character at a time, which keeps that saved work useful as you type.

**Bring your own model.** Drop any `.gguf` file into `%LOCALAPPDATA%\Cotabby\models` and it shows up in the model list. Base models work best. Set `COTABBY_MODELS_DIR` to keep models somewhere else.

</details>

## Using Cotabby

Start typing in almost any text field. When a gray suggestion appears, you have three choices.

| Key                    | What it does                                  |
| ---------------------- | --------------------------------------------- |
| `Tab`                  | Accept the next word, or the next phrase if you prefer that mode |
| `` ` `` (backtick)     | Accept the whole suggestion                   |
| `Esc`, `Enter`, or keep typing | Dismiss it                            |

Every shortcut can be changed under Settings, Shortcuts. Cotabby lives in the system tray. Left click the icon to open Settings, and right click it to pause, switch models, toggle **Typo correction** or **Hebrew / English switching**, or quit. Each correction switch works without the other.

## Install

Download the latest self-contained Windows x64 ZIP from [GitHub Releases](https://github.com/pupontech/cotabby-windows/releases) (extract into a new folder and run `Cotabby.exe`—no .NET runtime required), or run from source with Windows 10 version 2004+ (x64) and the [.NET 9 SDK](https://dotnet.microsoft.com/download):

```powershell
git clone https://github.com/pupontech/cotabby-windows.git
cd cotabby-windows
dotnet run --project src\Cotabby.App -c Release
```

The first launch opens a short setup that helps you pick a model and downloads it.

Cotabby asks for no special permissions. Reading the focused field, watching the keyboard and typing for you all work under a normal user account, so no administrator rights are needed. The one catch is that apps running as administrator, such as Task Manager, keep their text from normal processes, so Cotabby cannot suggest there.

Settings live in `%APPDATA%\Cotabby\settings.json`, models in `%LOCALAPPDATA%\Cotabby\models`, and the log in `%LOCALAPPDATA%\Cotabby\logs`.

## How the port maps to the macOS app

| Concern                 | macOS                      | Windows                                   |
| ----------------------- | -------------------------- | ----------------------------------------- |
| UI                      | SwiftUI and AppKit         | WPF                                       |
| Reading the focused field | Accessibility API        | UI Automation                             |
| Global keyboard         | `CGEventTap`               | Low-level keyboard hook                   |
| Inserting text          | `CGEvent`                  | `SendInput`, with a clipboard paste for long text |
| Local inference         | llama.cpp with Metal       | llama.cpp with Vulkan through LLamaSharp  |
| Spell checking          | `NSSpellChecker` and SymSpell | Windows spell checker and SymSpell; typo fixes use the embedded Rust Retype engine |
| Secret storage          | Keychain                   | DPAPI                                     |
| Menu bar                | `NSStatusItem`             | System tray                               |

### Parity with upstream

| Area | Status |
| --- | --- |
| Base-model prompt pipeline, token budgeting, token healing, decode stops | Ported |
| Output cleanup, seam guard, live spacing, dismissal memory, local word endings | Ported |
| One word at a time with the following words kept ready, and a pause matched to your typing rhythm | Ported |
| Predict-ahead while typing, with the next suggestion prefetched as the current one runs out and started as soon as the last word is accepted | Ported |
| Recent suggestions brought back after Backspace or retyping | Ported |
| Word and phrase acceptance limited to the text on screen, CJK chunking, trailing space, double tap | Ported |
| Which keys ask for a new suggestion, with Enter and most shortcuts dismissing it | Ported |
| Rebindable shortcuts, per-app overrides, global toggle | Ported |
| Inline ghost text over up to six rows, cut to one row when text follows, and a card under the caret otherwise | Ported |
| Ghost text in the host's font and size, with optional bold and italic, wrapped inside the field, with Electron editors woken | Ported |
| Suggestions kept to the conversation they were made for, and refreshed when the text on screen changes | Ported |
| Emoji picker with skin tone, gender, recents and popularity | Ported |
| Slash macros | Ported |
| Autocorrect | Ported, with the offline retype engine for English and Hebrew in place of the dictionaries |
| OpenAI-compatible endpoint engine, with streamed partial suggestions | Ported |
| Clipboard, app and extended context | Ported |
| Pause controls, per-app disable, battery saver and Energy Saver pause, terminal and sign-in exclusions | Ported |
| Quiet while Gmail shows its own Smart Compose suggestion | Ported |
| Power-based model switching, your own GGUF models | Ported |
| Searchable settings, first-run setup, performance pane with live CPU, memory and GPU graphs | Ported |
| Performance tracking toggle and recent request log | Ported |
| Opt-in typing history with Cotypist import, encrypted with AES-GCM under a DPAPI key | Ported |
| Screen context through OCR, with Windows.Media.Ocr in place of Vision | Ported |
| Streaming partial suggestions on screen, next-word prefetch behind a word ending or a spelling fix | Ported |
| Prompt prewarm when a field gains focus, and prompt checkpoints for hybrid models | Ported |
| Holding back while an input method composes text | Ported. Windows keeps another app's composition private, so the hold follows the input method's mode and the keys each language commits with |
| Apple Intelligence engine | Not applicable on Windows |
| Field indicator, Hugging Face model browser, live preview field in Settings | Not ported yet |
| Per-domain disable (a hidden option upstream), automatic updates (needs an installer) | Not ported |

## Local Development

```powershell
dotnet build Cotabby.sln
dotnet test Cotabby.sln
```

```
src/
  Cotabby.Core/        Pure logic. Suggestion pipeline, prompt and output policies, emoji, macros, spelling.
  Cotabby.Inference/   The llama.cpp engine, the endpoint engine and model downloads.
  Cotabby.Win32/       UI Automation, keyboard hook, text insertion, clipboard and other Windows interop.
  Cotabby.App/         The WPF tray app, overlay, settings and first-run setup.
tests/                 xUnit tests, most of them ported from upstream.
tools/                 Smoke tools for checking the real thing by hand.
```

`Cotabby.Core` has no Windows dependency, which is what keeps most of the behavior testable. Shared build settings live in `Directory.Build.props`, package versions in `Directory.Packages.props`, and warnings fail the build.

A few tests need something the build machine may not have, so they are skipped unless you opt in. Set `COTABBY_TEST_MODEL_PATH` to a downloaded `.gguf` file to run the model-backed runtime tests on the CPU, and set `COTABBY_CLIPBOARD_TEST=1` to run the test that uses the real clipboard.

| Tool | What it checks |
| --- | --- |
| `tools\Cotabby.Tools.InferenceSmoke` | One generation with the downloaded model |
| `tools\Cotabby.Tools.CoordinatorSmoke` | A typing session through the real pipeline, with a faked keyboard and field |
| `tools\Cotabby.Tools.AppSmoke` | The running app against a real Notepad window. It types for you, so run it while the PC is idle |

## Contributing

Issues and pull requests are welcome. Behavior should match upstream unless Windows needs something different, and most tests are ported from upstream for exactly that reason, so a change that breaks one deserves a close look.

## Acknowledgments

- [Msde-7/cotabby-windows](https://github.com/Msde-7/cotabby-windows) for the native Windows port this fork builds on.
- [Cotabby](https://github.com/FuJacob/cotabby) by FuJacob, jam-cai and akramj13. The design, the pipeline and most of the tests come from their work.
- [llama.cpp](https://github.com/ggerganov/llama.cpp) and [LLamaSharp](https://github.com/SciSharp/LLamaSharp) for local inference.
- [H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon) for the tray icon.
- [GitHub gemoji](https://github.com/github/gemoji) and Hugging Face for the emoji data and the downloadable models.
- [SymSpell](https://github.com/wolfgarbe/SymSpell) by Wolf Garbe for checking suggested words. The frequency dictionaries come from [Google Ngrams](https://books.google.com/ngrams) and licensed SCOWL and Hunspell word lists.

## License

Cotabby for Windows is licensed under the [GNU Affero General Public License v3.0](LICENSE), the same license as upstream. You can use, study, change and share the app. If you distribute a modified version, or make one available to people over a network, you must provide its source code under the same license.

Third-party dependencies, emoji data and downloadable model weights keep their own licenses. Bundled notices are reproduced in [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md).
