# Local voice for sentences with PHI

When a reply sentence carries PHI and the cloud TTS may not have it, PHIZero sends that
sentence to a local engine (`tts_on_phi: route_local`). The default local engine is
**`local-kokoro`** (`PHIZero.Kokoro`). **`local-piper`** still works as a fallback.

| Engine | Model | Licence of what you install | Notes |
|---|---|---|---|
| `local-kokoro` (default) | [Kokoro-82M v1.0](https://huggingface.co/hexgrad/Kokoro-82M), ONNX | Apache-2.0 (model, MisakiSharp), MIT (ONNX Runtime); no GPL | More natural voice; slower on CPU |
| `local-piper` | Piper voices, ONNX | `piper-tts` 1.3+ is GPL-3.0 | Fast on CPU; more robotic; runs as its own service |

PHIZero does not ship Piper. If you choose it, you run it yourself (for example as a small
local HTTP service, like `demo-dotnet/app/localtts.py`).

## Licence check

| Route | Pulls | Verdict |
|---|---|---|
| [KokoroSharp](https://github.com/Lyrcaxis/KokoroSharp) 0.8.5 (MIT) | MisakiSharp, ONNX Runtime, NAudio, NumSharp, Silk.NET OpenAL Soft, 66 MB of voices | no espeak-ng; not used, it brings audio playback parts PHIZero does not need |
| Older KokoroSharp (before 0.8) | espeak-ng binaries (GPL-3.0) | not used |
| **`PHIZero.Kokoro`**: ONNX Runtime + [MisakiSharp](https://www.nuget.org/packages/MisakiSharp) 2.2.0 | Apache-2.0, MIT | used; licence gate: 40 allow, 0 review, 0 deny |

MisakiSharp is a C# port of misaki (Kokoro's own text-to-phoneme engine). Its fallback for
words outside the lexicon (most patient names) is built from recorded espeak-ng output and
does not run or ship espeak-ng. MisakiSharp is published under Apache-2.0.

## Set up Kokoro

The model files are the same as the Python package's. Put them in one folder:

| File | Source | SHA-256 |
|---|---|---|
| `kokoro-v1.0.onnx` | [onnx-community/Kokoro-82M-v1.0-ONNX](https://huggingface.co/onnx-community/Kokoro-82M-v1.0-ONNX) `onnx/model.onnx` @ `1939ad2` | `8fbea51ea711f2af382e88c833d9e288c6dc82ce5e98421ea61c058ce21a34cb` |
| `tokenizer.json` | same repo, `tokenizer.json` @ `1939ad2` | (small text file) |
| `af_heart.bin` | same repo, `voices/af_heart.bin` @ `1939ad2` (any voice works) | `d583ccff3cdca2f7fae535cb998ac07e9fcb90f09737b9a41fa2734ec44a8f0b` |

```bash
b=https://huggingface.co/onnx-community/Kokoro-82M-v1.0-ONNX/resolve/1939ad2a8e416c0acfeecc08a694d14ef25f2231
mkdir -p models/kokoro && cd models/kokoro
curl -sSfL -o kokoro-v1.0.onnx $b/onnx/model.onnx
curl -sSfL -o tokenizer.json $b/tokenizer.json
curl -sSfL -o af_heart.bin $b/voices/af_heart.bin
sha256sum *        # compare with the table
```

Download once. At call time nothing leaves the process.

```csharp
using PHIZero.Kokoro;

using var voice = KokoroVoice.Load("models/kokoro", voice: "af_heart");
File.WriteAllBytes("reply.wav", voice.SynthesizeWav("Thanks Marisol, we will call you on 555 301 6613."));

foreach (var chunk in voice.Stream(text))   // float, 24 kHz mono, one sentence or clause at a time
    Play(chunk);
```

What the text step does:

* Phone numbers and digit runs of 5 or more (MRNs, member IDs) are read digit by digit.
  Years and times keep their normal reading.
* Long sentences are cut at commas, so the first audio is ready sooner.
* Text longer than Kokoro's 510-token window is cut into pieces and joined.
* Empty text gives no audio and no error.

The tests run the real model when `PHIZERO_KOKORO_DIR` names the folder; CI has no model, so
that one test returns early there.

## Use Piper instead

```yaml
engines:
  - {name: local-piper, kind: tts, phi_allowed: true, endpoint: "https://localtts:8443/tts"}
local_tts: local-piper
```

If `local_tts` is not set and the policy lists an engine named `local-kokoro`, PHIZero uses it.

## Speed on a PC CPU

5 fake sentences. PC CPU: Intel Xeon E5-1620 v3 (4 cores, 2014), ONNX Runtime 1.32 CPU, no GPU.
Real-time factor = synthesis time / audio length (lower is faster).

| Engine | Real-time factor (mean) | Time to first audio (median) |
|---|---|---|
| `local-kokoro`, .NET (`PHIZero.Kokoro`) | 0.57 | 2.8 s (1.5 s with a comma early in the sentence) |
| `local-kokoro`, Python (`phizero.kokoro`) | 0.68 | 3.2 s |
| `local-piper` (en_US-lessac-medium, Python) | 0.065 | 0.30 s |

Kokoro is faster than real time on this CPU but about 10 times slower than Piper. On a newer
CPU or a GPU it is faster; if first-audio time matters more than voice quality, choose Piper.
