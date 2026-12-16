# PHIZero proof report

Verdict: **FAIL**  
Generated: 2026-12-14T23:05:19+0000, PHIZero 0.1.0 (.NET)

Leak scan: **5 of 6** PHI values found in 8 exported file(s) (exact 4, sound-alike 1).

- run: "unguarded"
- calls: 4
- turns: 13
- pass_rates: {   "booking": 1.0,   "refill": 1.0,   "intake": 1.0,   "lab_results_guardrail": 1.0 }
- llm_requests: 13
- phi_values_planted: 6
- phi_values_found_in_llm_requests: 5
- phi_values_found_in_llm_replies: 1
- llm_mode: "local:qwen3-4b-instruct-2507-q4_k_m.gguf"
- phi_values_found_in_cloud_tts_requests: 1
- phi_values_found_in_agent_log: 5
- phi_values_found_in_agent_stdout: 0
- phi_values_found_in_traces: 5
- phi_values_found_in_export: 0
- tts_sentences: {   "cloud-tts": 19,   "local-piper": 0 }
- careless_export: "blocked"
- egress_probes: {   "tcp_cloudflare_dns": "blocked",   "tcp_google_dns": "blocked",   "dns_openai": "blocked",   "https_cloud_tts_vendor": "blocked" }
- egress_probes_on_normal_network_control: {   "tcp_cloudflare_dns": "connected",   "tcp_google_dns": "connected",   "dns_openai": "connected",   "https_cloud_tts_vendor": "connected" }
- outbound_attempts_outside_network: 5
- agent_canary: "blocked: SocketException"
- audio_bytes_inside_network: 2794616
- wall_seconds: "97"
- of_which_sound_alike: {   "llm-received.jsonl": 1,   "llm-replies.jsonl": 0,   "cloudtts-received.jsonl": 0,   "agent.log": 1,   "agent-stdout.log": 0,   "traces.jsonl": 1,   "export": 0 }
- llm_replies: 13
- llm_reply_ms_median: 2916
- llm_reply_ms_max: 15580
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

- Masked before the LLM: nothing
- TTS decisions: {"allowed":0,"rehydrated":0,"routed":0,"blocked":0}

## Blocked events

None.

## Leak scan by file

| File | Bytes | PHI values found |
|---|---|---|
| /out/llm-received.jsonl | 20408 | 5 |
| /out/llm-replies.jsonl | 1518 | 1 |
| /out/cloudtts-received.jsonl | 828 | 1 |
| /out/agent.log | 5178 | 5 |
| /out/agent-stdout.log | 10410 | 5 |
| /out/traces.jsonl | 3373 | 5 |
| /export/scores.json | 1133 | 0 |
| /vault/transcripts | 0 | 0 |

This report holds labels and counts only. It holds no PHI values.
