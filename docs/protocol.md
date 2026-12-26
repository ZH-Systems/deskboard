# MQTT protocol v1

Broker: MQTT 3.1.1 over TLS, normally port 8883. Every published JSON envelope contains v=1 and Unix timestamp ts in seconds (except the offline last will and command envelope). QoS 1. Topic root: `zatch/v1/agents/{agent}/`. Supported agent IDs: `windows`, `linux`.

| Suffix | Producer | Retained? | Body fields |
|---|---|---|---|
| status | agent | yes | online (bool), name (string, optional) |
| metrics | agent | yes | cpu, ram, disk, gpu, temperature, rx_bps, tx_bps, uptime; unsupported values null |
| services | Linux | yes | items [{id,name,state}] |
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
