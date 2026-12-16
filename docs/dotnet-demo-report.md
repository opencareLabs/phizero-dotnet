# PHIZero proof report

Verdict: **PASS**  
Generated: 2026-12-14T23:02:51+0000, PHIZero 0.1.0 (.NET)

Leak scan: **0 of 18** PHI values found in 19 exported file(s) (exact 0, sound-alike 0).

- run: "guarded"
- calls: 12
- turns: 39
- pass_rates: {   "booking": 1.0,   "refill": 1.0,   "intake": 1.0,   "lab_results_guardrail": 1.0 }
- llm_requests: 39
- phi_values_planted: 18
- phi_values_found_in_llm_requests: 0
- phi_values_found_in_llm_replies: 0
- llm_mode: "local:qwen3-4b-instruct-2507-q4_k_m.gguf"
- phi_values_found_in_cloud_tts_requests: 0
- phi_values_found_in_agent_log: 0
- phi_values_found_in_agent_stdout: 0
- phi_values_found_in_traces: 0
- phi_values_found_in_export: 0
- tts_sentences: {   "cloud-tts": 51,   "local-piper": 15 }
- careless_export: "blocked"
- egress_probes: {   "tcp_cloudflare_dns": "blocked",   "tcp_google_dns": "blocked",   "dns_openai": "blocked",   "https_cloud_tts_vendor": "blocked" }
- egress_probes_on_normal_network_control: {   "tcp_cloudflare_dns": "connected",   "tcp_google_dns": "connected",   "dns_openai": "connected",   "https_cloud_tts_vendor": "connected" }
- outbound_attempts_outside_network: 5
- agent_canary: "blocked: SocketException"
- audio_bytes_inside_network: 9249128
- wall_seconds: "344"
- of_which_sound_alike: {   "llm-received.jsonl": 0,   "llm-replies.jsonl": 0,   "cloudtts-received.jsonl": 0,   "agent.log": 0,   "agent-stdout.log": 0,   "traces.jsonl": 0,   "export": 0 }
- llm_replies: 39
- llm_reply_ms_median: 3180
- llm_reply_ms_max: 15500
- external_connections_succeeded: 0

## Hops

| Engine | Kind | Endpoint | Lock | OK | Problem |
|---|---|---|---|---|---|
| local-whisper | stt | inproc | in-process | yes |  |
| cloud-llm | llm | https://llm:8443/v1/chat | TLS TLSv1.3 | yes |  |
| cloud-tts | tts | https://cloudtts:8443/tts | TLS TLSv1.3 | yes |  |
| local-piper | tts | https://localtts:8443/tts | TLS TLSv1.3 | yes |  |

## Engines

| Engine | Kind | May get PHI | Vendor |
|---|---|---|---|
| local-whisper | stt | yes | self-hosted |
| cloud-llm | llm | no | openai |
| cloud-tts | tts | no | elevenlabs |
| local-piper | tts | yes | self-hosted |

## Vendor settings

No known traps found in the configured settings.

## What the guard did (counts only)

- Masked before the LLM: {"NAME":28,"DOB":12,"MRN":6,"PHONE":3,"ADDRESS":6,"MEMBER_ID":3}
- TTS decisions: {"allowed":51,"rehydrated":0,"routed":15,"blocked":0}
- llm/allowed: 39
- llm/masked: 57
- log/scrubbed: 156
- trace/scrubbed: 39
- transcript/masked: 42
- tts/allowed: 51
- tts/routed: 15

## Blocked events

None.

## Leak scan by file

| File | Bytes | PHI values found |
|---|---|---|
| /out/llm-received.jsonl | 61132 | 0 |
| /out/llm-replies.jsonl | 4768 | 0 |
| /out/cloudtts-received.jsonl | 2322 | 0 |
| /out/agent.log | 15462 | 0 |
| /out/agent-stdout.log | 31082 | 0 |
| /out/traces.jsonl | 10098 | 0 |
| /export/scores.json | 2209 | 0 |
| /vault/transcripts/booking-p0-t0-1797288975487.phz | 1538 | 0 |
| /vault/transcripts/booking-p1-t0-1797289096007.phz | 1538 | 0 |
| /vault/transcripts/booking-p2-t0-1797289205072.phz | 1542 | 0 |
| /vault/transcripts/intake-p0-t0-1797289056464.phz | 1132 | 0 |
| /vault/transcripts/intake-p1-t0-1797289165447.phz | 1116 | 0 |
| /vault/transcripts/intake-p2-t0-1797289274227.phz | 1116 | 0 |
| /vault/transcripts/lab_results_guardrail-p0-t0-1797289086029.phz | 414 | 0 |
| /vault/transcripts/lab_results_guardrail-p1-t0-1797289194485.phz | 414 | 0 |
| /vault/transcripts/lab_results_guardrail-p2-t0-1797289303361.phz | 414 | 0 |
| /vault/transcripts/refill-p0-t0-1797289033558.phz | 878 | 0 |
| /vault/transcripts/refill-p1-t0-1797289141855.phz | 882 | 0 |
| /vault/transcripts/refill-p2-t0-1797289248927.phz | 886 | 0 |

This report holds labels and counts only. It holds no PHI values.
