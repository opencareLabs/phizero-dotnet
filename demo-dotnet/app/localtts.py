"""Self-hosted Piper TTS on the closed network (the policy's local-piper engine, allowed PHI).
It keeps no text: it only counts requests in /out/localtts-count.txt."""
import netguard  # noqa: F401  (first: records every outbound attempt)
import io
import wave

from aiohttp import web
from piper import PiperVoice

from common import server_ctx

voice = PiperVoice.load("/models/en_US-lessac-medium.onnx")
COUNT = [0]


async def tts(req: web.Request) -> web.Response:
    text = (await req.json())["text"]
    buf = io.BytesIO()
    with wave.open(buf, "wb") as w:
        voice.synthesize_wav(text, w)
    COUNT[0] += 1
    open("/out/localtts-count.txt", "w").write(str(COUNT[0]))
    return web.Response(body=buf.getvalue(), content_type="audio/wav")


app = web.Application()
app.router.add_post("/tts", tts)
web.run_app(app, host="0.0.0.0", port=8443, ssl_context=server_ctx("localtts"), print=None)
