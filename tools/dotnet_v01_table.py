"""Collect the .NET v0.1 demo runs into docs/dotnet-v01-demo-runs.json and print one line per run."""
import json
import re
from pathlib import Path

runs = Path("demo-dotnet/runs")
names = [f"v01-{n}-guarded" for n in range(1, 6)] + ["v01-unguarded"]
keys = ["calls", "turns", "llm_requests", "llm_replies", "phi_values_planted", "phi_values_found_in_llm_requests",
        "phi_values_found_in_llm_replies", "phi_values_found_in_cloud_tts_requests", "phi_values_found_in_agent_log",
        "phi_values_found_in_agent_stdout", "phi_values_found_in_traces", "phi_values_found_in_export",
        "of_which_sound_alike", "pass_rates", "tts_sentences", "external_connections_succeeded",
        "outbound_attempts_outside_network", "agent_canary", "careless_export", "llm_reply_ms_median", "llm_reply_ms_max",
        "wall_seconds", "llm_mode"]
out = {}
for n in names:
    d = runs / n
    num = json.loads((d / "out" / "demo-numbers.json").read_text())
    rep = json.loads((d / "report" / "phizero-report.json").read_text())
    om = d / "out" / "overmask.json"
    led = [json.loads(line) for line in open(d / "out" / "events.jsonl")] if (d / "out" / "events.jsonl").exists() else []
    peak = {}
    raw = (d / "out" / "mem-peak.txt").read_bytes()
    for line in raw.decode("utf-8", "ignore").splitlines():
        m = re.match(r"(\S+) peak_mib=(\d+)", line.strip("\ufeff"))
        if m:
            peak[m.group(1)] = int(m.group(2))
    ls = rep["leak_scan"]
    out[n] = {**{k: num.get(k) for k in keys},
              "report_verdict": rep["verdict"], "report_impl": rep.get("phizero_impl"),
              "report_leak_scan": {k: ls[k] for k in ("secrets_checked", "secrets_found", "secrets_found_exact", "secrets_found_fuzzy")},
              "report_files_scanned": len(ls["files"]),
              "hops": [f"{h['engine']}: {h['lock']}" for h in rep["hops"]],
              "vendor_fails": [f["setting"] for f in rep["vendor_findings"] if f["severity"] == "fail"],
              "masked_before_llm": rep["masked_before_llm"], "tts_decisions": rep["tts"],
              "llm_dropped": sum(1 for e in led if e["hop"] == "llm" and e["action"] == "blocked"),
              "masked_by_final_check": sum(1 for e in led if e.get("reason") == "found by the final check"),
              "overmask": json.loads(om.read_text()) if om.exists() else None,
              "agent_routes": [" ".join(x.split()[:3]) for x in (d / "out" / "agent-routes.txt").read_bytes().decode("utf-16")
                               .strip("\ufeff").strip().splitlines()[1:] if x.strip()],
              "mem_peak_mib": peak}
Path("docs/dotnet-v01-demo-runs.json").write_text(json.dumps(out, indent=1), encoding="utf-8")
for n, r in out.items():
    o = r["overmask"] or {}
    print(n, r["report_verdict"], "llm", r["phi_values_found_in_llm_requests"], "replies", r["phi_values_found_in_llm_replies"],
          "tts", r["phi_values_found_in_cloud_tts_requests"], "log", r["phi_values_found_in_agent_log"],
          "stdout", r["phi_values_found_in_agent_stdout"], "traces", r["phi_values_found_in_traces"],
          "export", r["phi_values_found_in_export"], "report", r["report_leak_scan"], "fuzzy", r["of_which_sound_alike"],
          "pass", r["pass_rates"], "ttsN", r["tts_sentences"], "ext", r["external_connections_succeeded"], "/",
          r["outbound_attempts_outside_network"], "om", o.get("script_words_masked"), o.get("script_words_not_phi"),
          o.get("phi_free_turn_words_masked"), o.get("phi_free_turn_words_heard"), "ms", r["llm_reply_ms_median"],
          r["llm_reply_ms_max"], "wall", r["wall_seconds"], "drop", r["llm_dropped"], "final", r["masked_by_final_check"],
          "mem", r["mem_peak_mib"], "routes", r["agent_routes"], "vfail", r["vendor_fails"])
