"""Fixed read-only Docker inventory and metrics, collected by the local timer.

Only the privileged collector accesses the Docker socket. The agent sees a bounded,
atomic snapshot; no dynamically supplied CLI arguments or container control.
"""
import hashlib
import json
import math
import os
from pathlib import Path
import re
import subprocess
import tempfile
import time

DOCKER = ["/usr/bin/docker", "--host", "unix:///var/run/docker.sock"]
MAX_INVENTORY = 128
MAX_SNAPSHOT_BYTES = 131072
SIZE_REFRESH = 60
SIZE_MAX_AGE = 120
MAX_BYTES = 2**53 - 1  # exact JSON/firmware representation
METRICS = ("cpu_percent", "memory_bytes", "memory_limit_bytes", "memory_percent", "storage_bytes")
SIZE_RE = re.compile(r"^([0-9]+(?:\.[0-9]+)?)\s*([kKMGTPE]i?B|B)$")
ID_RE = re.compile(r"^[0-9a-f]{64}$")
NAME_RE = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]*")


def rows(*args, timeout):
    result = subprocess.run([*DOCKER, *args, "--format", "{{json .}}"],
                            check=True, capture_output=True, text=True, timeout=timeout)
    return [json.loads(line) for line in result.stdout.splitlines()]


def byte_size(text):
    if not isinstance(text, str):
        return None
    m = SIZE_RE.fullmatch(text.strip())
    if not m:
        return None
    number, unit = m.groups()
    exponent = 0 if unit == "B" else "KMGTPE".index(unit[0].upper()) + 1
    value = float(number) * (1024 if "i" in unit else 1000) ** exponent
    return round(value) if math.isfinite(value) and 0 <= value <= MAX_BYTES else None


def percent(text):
    if not isinstance(text, str) or not text.strip().endswith("%"):
        return None
    try:
        value = float(text.strip()[:-1])
        return round(value, 1) if math.isfinite(value) and 0 <= value <= 100000 else None
    except ValueError:
        return None


def display_name(name):
    """Stable, bounded name across container recreation; avoid truncation collisions."""
    if not isinstance(name, str) or not NAME_RE.fullmatch(name):
        return None
    return name if len(name) <= 63 else name[:50] + "-" + hashlib.sha256(name.encode()).hexdigest()[:12]


def collect(cache=None, now=None):
    now = time.time() if now is None else now
    cache = cache or {}
    inventory = rows("ps", "-a", "--no-trunc", timeout=4)
    items = []
    for row in inventory:
        name, state, cid = display_name(row["Names"]), row["State"], row["ID"]
        if isinstance(name, str) and name and isinstance(state, str) and isinstance(cid, str) and ID_RE.fullmatch(cid):
            status = row.get("Status", "")
            if state == "running" and isinstance(status, str):
                if status.endswith("(unhealthy)"):
                    state = "unhealthy"
                elif status.endswith("(healthy)"):
                    state = "healthy"
                elif status.endswith("(health: starting)"):
                    state = "starting"
            items.append((cid, {"id": name, "name": name, "state": state[:23],
                                "kind": "docker", **dict.fromkeys(METRICS)}))
    items = sorted(items, key=lambda pair: (pair[1]["name"].casefold(), pair[1]["name"]))[:MAX_INVENTORY]

    # Docker stats already accounts for the platform's memory cache conventions.
    # CPU can exceed 100% when more than one logical core is used.
    try:
        stats = {r["ID"]: r for r in rows("stats", "--no-stream", "--no-trunc", timeout=5)}
    except (OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError):
        stats = {}
    for cid, item in items:
        row = stats.get(cid)
        if not isinstance(row, dict):
            continue
        memory = row.get("MemUsage")
        usage, _, limit = memory.partition("/") if isinstance(memory, str) else ("", "", "")
        item.update(cpu_percent=percent(row.get("CPUPerc")), memory_bytes=byte_size(usage),
                    memory_limit_bytes=byte_size(limit), memory_percent=percent(row.get("MemPerc")))

    # Size calculation can be expensive. Cache by immutable full container ID,
    # not name, and never represent a failed or expired measurement as zero.
    if not -5 <= now - cache.get("attempt", -1e9) < SIZE_REFRESH:
        cache = {**cache, "attempt": now}
        try:
            sizes = {}
            selected={cid for cid,_ in items}
            for row in rows("ps", "-a", "--no-trunc", "--size", timeout=8):
                cid, size = row["ID"], row.get("Size")
                if isinstance(cid, str) and cid in selected and isinstance(size, str):
                    sizes[cid] = byte_size(size.split(" (", 1)[0])
            cache = {"attempt": now, "ts": now, "sizes": sizes}
        except (OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError):
            pass
    if -5 <= now - cache.get("ts", -1e9) <= SIZE_MAX_AGE:
        for cid, item in items:
            item["storage_bytes"] = cache.get("sizes", {}).get(cid)
    return [item for _, item in items], cache


def write_snapshot(path: Path, data: dict):
    fd, tmp = tempfile.mkstemp(prefix=".containers-", dir=path.parent)
    try:
        with os.fdopen(fd, "w") as fp:
            json.dump(data, fp, separators=(",", ":"), allow_nan=False)
            fp.flush()
            os.fchmod(fp.fileno(), 0o640)
            os.fsync(fp.fileno())
        os.replace(tmp, path)
    finally:
        Path(tmp).unlink(missing_ok=True)


def read_snapshot(path: str, now=None):
    """Fail closed on omitted, stale or malformed snapshots, accepting old rows."""
    try:
        with Path(path).open("rb") as fp:
            raw = fp.read(MAX_SNAPSHOT_BYTES + 1)
        if len(raw) > MAX_SNAPSHOT_BYTES:
            return [], "unavailable"
        data = json.loads(raw)
        stamp = data["ts"]
        if type(stamp) not in (int, float):
            return [], "unavailable"
        age = (time.time() if now is None else now) - stamp
        if data["ok"] is not True or not -5 <= age <= 30:
            return [], "unavailable"
        items = data["items"]
        if not isinstance(items, list) or len(items) > MAX_INVENTORY:
            return [], "unavailable"
        result = []
        for item in items:
            if not isinstance(item, dict):
                return [], "unavailable"
            if any(not isinstance(item.get(key), str) or not item[key] or len(item[key]) > size
                   for key, size in (("id", 63), ("name", 63), ("state", 23))):
                return [], "unavailable"
            out = {key: item[key] for key in ("id", "name", "state")}
            if item.get("kind") == "docker":
                out["kind"] = "docker"
            for key in METRICS:
                if key not in item:
                    continue
                value = item[key]
                maximum = 100000 if key.endswith("percent") else MAX_BYTES
                # Explicitly reject booleans, nonfinite and negative values.
                out[key] = value if type(value) in (int, float) and 0 <= value <= maximum else None
            result.append(out)
        return result, "enabled"
    except (OSError, ValueError, TypeError, KeyError, OverflowError):
        return [], "unavailable"


def read_cache(path):
    try:
        with path.open("rb") as fp:
            raw = fp.read(65537)
        if len(raw) > 65536:
            return {}
        cache = json.loads(raw)
        if not isinstance(cache, dict):
            return {}
        result = {k: cache[k] for k in ("attempt", "ts")
                  if type(cache.get(k)) in (int, float) and math.isfinite(cache[k])}
        sizes = cache.get("sizes", {})
        if isinstance(sizes, dict):
            result["sizes"] = {k: v for k, v in sizes.items() if ID_RE.fullmatch(k)
                               and (v is None or type(v) is int and 0 <= v <= MAX_BYTES)}
        return result
    except (OSError, ValueError, TypeError, KeyError, OverflowError):
        return {}


def main():
    path = Path("/run/zatch-docker/containers.json")
    cache_path = path.with_name("size-cache.json")
    try:
        items, cache = collect(read_cache(cache_path))
        write_snapshot(cache_path, cache)
    except (OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError) as exc:
        write_snapshot(path, {"ts": time.time(), "ok": False, "items": []})
        print("Docker inventory unavailable:", type(exc).__name__, flush=True)
        raise SystemExit(1)
    write_snapshot(path, {"ts": time.time(), "ok": True, "items": items})


if __name__ == "__main__":
    main()
