"""Make the fake-patient caller audio once, locally (Kokoro af_heart, --network none). Same lines as the demo caller.
Needs phizero with the kokoro extra and the Kokoro files in /kokoro (docs/local-tts.md)."""
import io
import json
import os
import wave

from caller import scenarios
from phizero.evals import fake_patients
from phizero.kokoro import KokoroVoice

tts = KokoroVoice.load(os.environ.get("KOKORO_DIR", "/kokoro"))
os.makedirs("/work/audio", exist_ok=True)
patients = fake_patients(3)
turns = []
for pi, p in enumerate(patients):
    for name, ts in scenarios(p).items():
        for i, (said, expect) in enumerate(ts):
            f = f"audio/{name}-p{pi}-{i}.wav"
            buf = io.BytesIO()
            with wave.open(buf, "wb") as w:
                tts.synthesize_wav(said, w)
            open("/work/" + f, "wb").write(buf.getvalue())
            turns.append({"patient": pi, "scenario": name, "turn": i, "said": said, "expect": expect, "wav": f})
json.dump(turns, open("/work/turns.json", "w"), indent=1)
json.dump([{"patient": pi, "value": s.value, "label": s.label} for pi, p in enumerate(patients) for s in p.secrets()],
          open("/work/secrets.json", "w"), indent=1)
print(len(turns), "turns")
