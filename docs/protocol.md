# MQTT protocol v1

Broker: MQTT 3.1.1 over TLS, normally port 8883. Every published JSON envelope contains v=1 and Unix timestamp ts in seconds (except the offline last will and command envelope). QoS 1. Topic root: `zatch/v1/agents/{agent}/`. Supported agent IDs: `windows`, `linux`.

| Suffix | Producer | Retained? | Body fields |
|---|---|---|---|
| status | agent | yes | online (bool), name (string, optional) |
| metrics | agent | yes | cpu, ram, disk, gpu, temperature, rx_bps, tx_bps, uptime; unsupported values null |
| services | Linux | yes | items [{id,name,state,kind,cpu_percent,memory_bytes,memory_limit_bytes,memory_percent,storage_bytes}], docker_monitoring |
| actions | agent | yes | items [{id,label,confirm}] |
| notifications | Windows | **no** | id, app, title, body, ts |
| commands | display | **no** | v, id, action, expires |
| results | agent | **no** | id, ok, message |

Example command:

```json
{"v":1,"id":"60c4e710e1f2bc88","action":"mute","expires":1798234567}
```

Generate an unpredictable ID; expires is current Unix seconds plus 25. Agent rejects IDs outside ASCII letters, digits, underscore and hyphen; retained commands; expired or more than 60-second future commands; unknown protocol, actions not allowlisted, and duplicated request IDs. Duplicate cache is in process RAM for 120 sec. The broker is configured without persistence. A machine restart during the TTL is not an exactly-once guarantee. Do not retry ambiguous commands automatically.

Agent action IDs are locally configured, never executable arguments supplied over MQTT. The user interface honors confirm but broker ACLs and agent allowlists are the actual authorization boundary. Do not share the display MQTT credential. No message notifications, requests, or results are retained by design. User action results mean a process was dispatched or a built-in operation was performed, not that an external command exited successfully.

Metrics are considered stale after 25 seconds; if clock synchronization fails, the display does not establish a TLS broker connection. On disconnect, hosts are treated offline, even if old metric values are still present.

Display currently stores the latest 30 unique notifications in volatile RAM; it does not synchronize unread state back to Teams/Discord, retrieve historical messages, or expose remote shell functionality.

## Service metrics

Optional container fields are backward compatible with earlier firmware and snapshots.
`kind: "docker"` identifies container rows; health checks use `kind: "health"`.
CPU is Docker's percentage (100% = one logical core); RAM is Docker's reported usage
and limit with bytes and percent. Storage is the container's **writable layer** bytes,
not the image layers, volumes or bind mounts. CPU/RAM refresh on the collector's
five-second-after-completion timer; size measurements are attempted every 60 seconds,
cached by full container ID and expire after 120 seconds. Unknown values are null,
not zero. Service snapshots older than 25 seconds are hidden by the display.
The existing 32-row limit and 12 KiB display payload cap remain.

## Remote firmware installation

Separate topics under `zatch/v1/device/`:

| Topic | Producer | Consumer | Retained? | Fields (v=1) |
|---|---|---|---|---|
| status | display | windows | yes | ts, version, elf_sha256 (64 lowercase hex), slot, verified, busy |
| ota/request | windows | display | no | id (32 lowercase hex), elf_sha256, expires |
| ota/result | display | windows | no | ts, id, state, message |

The display sends status every five seconds while connected. Windows treats status
older than 25 seconds (or over 10 seconds in the future) as stale. Requests expire
in at most 60 seconds; the firmware rejects retained replays, invalid IDs, hashes,
expiry and duplicate IDs within that window. Requests specify only the expected
full application ELF SHA256; they cannot specify a URL, credentials or shell
commands. The firmware validates the incoming image descriptor against that hash
before writing the image, uses its configured private HTTPS endpoint and normal
rollback checks. Results are accepted, downloading, verifying, restarting,
current or failed. Windows reports success only after a fresh status names the
expected ELF and a verified boot. No automatic retries or installs on startup.
The display credential cannot issue remote update requests; the Windows credential
cannot forge device status/results; the Linux credential can do neither.
