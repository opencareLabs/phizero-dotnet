# Phone calls: Twilio Media Streams and Azure Communication Services

`PHIZero.Telephony` runs one phone call through PHIZero over the provider's media WebSocket. It needs no
extra packages (System.Net.WebSockets and System.Text.Json).

| Provider | Class | Audio in | Audio out | Caller's number |
|---|---|---|---|---|
| Twilio Media Streams (`<Connect><Stream>`, bidirectional) | `TwilioMediaStream` | `media`, 8 kHz mu-law | `media` frames of 20 ms, then a `mark` per reply; `clear` stops playback | pass it as `<Parameter name="From" value="{{From}}"/>`; read from `start.customParameters` |
| ACS Call Automation media streaming (bidirectional) | `AcsMediaStream` | `AudioData`, 16-bit PCM, 16 or 24 kHz (from `AudioMetadata`) | `AudioData` frames of 20 ms; `StopAudio` stops playback | `participantRawID` `4:+1...` |
| ACS real-time transcription | `AcsMediaStream` | `TranscriptionData` (final results only) | as above | `participantRawID` |

## What happens to PHI

1. The caller's number from the call metadata is put in the call's vault as `PHONE`. It is masked if the caller
   or the model says it, and PhoneCall never logs it or puts it on a trace. The Twilio account id is never read.
2. Each finished utterance from your speech to text (`IPhoneSpeechToText`), each final ACS transcript, and keypad
   digits ended with `#`, is masked with the agent's last question as context, then sent to the model through
   `PHIZeroChatClient` (the final check runs before the model call).
3. The reply, still with tokens, is cut into sentences by `TtsStream`. A sentence with PHI is spoken by the local
   voice the policy names in `local_tts` (for example Kokoro), a clean one by the cloud voice. Audio is resampled to
   the line's rate and sent back in the provider's format.
4. Logs carry counts only. The trace has one `phone.turn` span per turn with the events `phone.turn`, `tts.routed`
   and `tts.cloud` (`PhoneCall.EventNames`); give these to `PHIScrubProcessor`.

ACS real-time transcription is a cloud speech-to-text hop that hears PHI, as every STT must. List it in the policy
as an STT engine with `phi_allowed: true` only if your agreement with Microsoft covers it, or use a local STT.

```csharp
app.Map("/twilio", async ctx =>
{
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
    var call = new PhoneCall(guard, new TwilioMediaStream(), modelClient, "cloud-llm", "cloud-tts",
        new Dictionary<string, IPhoneVoice> { ["cloud-tts"] = cloudVoice, ["local-kokoro"] = PhoneVoice.From(KokoroVoice.SampleRate, kokoro.Stream) },
        stt: localStt, log: logger) { Greeting = "Thanks for calling. Who am I speaking with?" };
    await call.RunAsync(ws, ctx.RequestAborted);
});
```

For ACS, pass `new AcsMediaStream()` and `callId:` the call connection id from Call Automation.

## Tested

`tests/PHIZero.Tests/TelephonyTests.cs`, with local stand-ins only (no Twilio or Azure account): a fake provider on a
loopback WebSocket sends the start, caller audio (or ACS transcripts) and stop; a scripted STT; a worst-case model
that repeats every token and says the caller's real first name; recording voices. For 3 fake patients on Twilio, ACS
with a local STT, and ACS with its own transcription: 0 of 18 details in what the model received, the cloud voice,
the logs and the traces; all 18 reached the local voice; the caller's number from the metadata appears in none of the
four. The wire tests check the message shapes, frame sizes, mu-law and resampling.

Not tested: a real Twilio or ACS call, real phone audio, barge-in (the adapter can send `clear` / `StopAudio`, but
PhoneCall does not detect barge-in), and DTMF on ACS beyond parsing.
