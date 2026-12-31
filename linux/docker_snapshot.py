"""Fixed read-only Docker inventory, run only by the local systemd timer.

The MQTT agent reads the atomic snapshot, never receives access to the Docker socket.
"""
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time


def collect():
    result = subprocess.run(
        ["/usr/bin/docker", "--host", "unix:///var/run/docker.sock",
         "ps", "-a", "--format", "{{json .}}"],
        check=True, capture_output=True, text=True, timeout=5,
    )
    items = []
    for line in result.stdout.splitlines():
        row = json.loads(line)
        name, state = row["Names"], row["State"]
        if isinstance(name, str) and name and isinstance(state, str):
            status = row.get("Status", "")
            if state == "running" and isinstance(status, str):
                if status.endswith("(unhealthy)"):
                    state = "unhealthy"
                elif status.endswith("(healthy)"):
                    state = "healthy"
                elif status.endswith("(health: starting)"):
                    state = "starting"
            items.append({"id": name[:63], "name": name[:63], "state": state[:23]})
    return sorted(items, key=lambda row: row["name"].casefold())[:32]


def write_snapshot(path: Path, data: dict):
    fd, tmp = tempfile.mkstemp(prefix=".containers-", dir=path.parent)
    try:
        with os.fdopen(fd, "w") as fp:
            json.dump(data, fp, separators=(",", ":"))
            fp.flush()
            os.fchmod(fp.fileno(), 0o640)
            os.fsync(fp.fileno())
        os.replace(tmp, path)
    finally:
        Path(tmp).unlink(missing_ok=True)


def read_snapshot(path: str, now=None):
    """Fail closed on omitted, stale or malformed snapshots."""
    try:
        with Path(path).open("rb") as fp:
            raw = fp.read(32769)
        if len(raw) > 32768:
            return [], "unavailable"
        data = json.loads(raw)
        stamp = data["ts"]
        if type(stamp) not in (int, float):
            return [], "unavailable"
        age = (time.time() if now is None else now) - stamp
        if data["ok"] is not True or not -5 <= age <= 30:
            return [], "unavailable"
        items = data["items"]
        if not isinstance(items, list) or len(items) > 32:
            return [], "unavailable"
        for item in items:
            if not isinstance(item, dict):
                return [], "unavailable"
            if any(not isinstance(item.get(key), str) or not item[key] or len(item[key]) > size
                   for key, size in (("id", 63), ("name", 63), ("state", 23))):
                return [], "unavailable"
        return [{"id": i["id"], "name": i["name"], "state": i["state"]} for i in items], "enabled"
    except (OSError, ValueError, TypeError, KeyError, OverflowError):
        return [], "unavailable"


def main():
    path = Path("/run/zatch-docker/containers.json")
    try:
        items = collect()
    except (OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError) as exc:
        write_snapshot(path, {"ts": time.time(), "ok": False, "items": []})
        # Do not dump the Docker CLI's environment or arbitrary command text.
        print("Docker inventory unavailable:", type(exc).__name__, flush=True)
        raise SystemExit(1)
    write_snapshot(path, {"ts": time.time(), "ok": True, "items": items})


if __name__ == "__main__":
    main()
