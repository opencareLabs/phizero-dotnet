"""Write fuzz/seeds/: a few inputs per target (first byte picks the target, as in fuzz/PHIZero.Fuzz/Program.cs).

    python fuzz/make_seeds.py

Fake values only.
"""
from pathlib import Path

TEXT = [
    "My name is Marisol Quentaro, MRN 01815908, call 555 301 6613.",
    "m-a-r-i-s-o-l q-u-e-n-t-a-r-o and five five five three zero one six six one three",
    "I work at Quillon Freight; plate KJ51 ZRW; she is ninety-three years old. [NAME_1] [MRN_2]",
    "The building is 100 years old. i work at home depot. ZX860913909",
    "Dr. Smith said: take 20 mg at 9 am. Then call back on 01/02/1958!",
]
PHONE = [
    '{"event":"start","start":{"streamSid":"MZ00000000000000000000000000000000","mediaFormat":{"encoding":"audio/x-mulaw","sampleRate":8000,"channels":1},"customParameters":{"from":"+15550000000"}}}',
    '{"event":"media","media":{"track":"inbound","payload":"//8AAP//"}}',
    '{"event":"dtmf","dtmf":{"digit":"5"}}',
    '{"kind":"AudioMetadata","audioMetadata":{"encoding":"PCM","sampleRate":16000,"channels":1}}',
    '{"kind":"TranscriptionData","transcriptionData":{"text":"My MRN is 01815908","resultStatus":"Final","participantRawID":"4:+15550000000"}}',
]
TARGETS = 6  # KnownValues, LeakScanText, SpelledForms, KokoroText, SharedRules, PhoneMessages; then Sealing

out = Path(__file__).resolve().parent / "seeds"
out.mkdir(exist_ok=True)
for t in range(TARGETS):
    for i, s in enumerate(PHONE if t == 5 else TEXT):
        (out / f"seed-{t}-{i}").write_bytes(bytes([t]) + s.encode())
(out / "seed-crypto").write_bytes(bytes([TARGETS]) + b"phizero fake vault bytes")
