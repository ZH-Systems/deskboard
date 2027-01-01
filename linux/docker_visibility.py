"""Persist and validate display-only Docker preferences (never Docker commands)."""
from dataclasses import dataclass
from docker_snapshot import MAX_INVENTORY
import json
import os
from pathlib import Path
import re
import tempfile

DISPLAY_LIMIT = 32
NAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,62}")
REQUEST_ID = re.compile(r"[0-9a-f]{32}")
MAX_PREF_BYTES = 4096


@dataclass(frozen=True)
class Visibility:
    mode: str = "all"
    names: tuple[str, ...] = ()

    @classmethod
    def parse(cls, data, limit=DISPLAY_LIMIT):
        if not isinstance(data, dict) or data.get("mode") not in ("all", "selected"):
            raise ValueError("Choose all or selected containers")
        names = data.get("names")
        if not isinstance(names, list) or len(names) > limit:
            raise ValueError(f"Choose at most {limit} containers")
        if any(not isinstance(name, str) or not NAME.fullmatch(name) for name in names):
            raise ValueError("Invalid container name")
        if len(set(names)) != len(names) or (data["mode"] == "all" and names):
            raise ValueError("Invalid container selection")
        return cls(data["mode"], tuple(names))

    def to_dict(self):
        return {"mode": self.mode, "names": list(self.names)}

    def filter(self, items, limit):
        if self.mode == "all":
            return items[:limit]
        included = set(self.names)
        return [item for item in items if item["name"] in included][:limit]


def filter_services(items, state, visibility, health_count):
    """Return displayed Docker rows and the independent full selector catalog."""
    limit = DISPLAY_LIMIT - health_count
    unique = {}
    for item in items:
        if NAME.fullmatch(item["name"]):
            unique.setdefault(item["name"], item)
    containers = sorted(unique.values(), key=lambda item: (item["name"].casefold(), item["name"]))
    visible = visibility.filter(containers, limit)
    catalog = {
        "docker_monitoring": state,
        "containers": [item["name"] for item in containers],
        "mode": visibility.mode,
        "selected": list(visibility.names),
        "limit": limit,
        "visible": len(visible),
        "inventory_capped": len(items) >= MAX_INVENTORY,
    }
    return visible, catalog


def read_visibility(path: Path):
    try:
        with path.open("rb") as fp:
            raw = fp.read(MAX_PREF_BYTES + 1)
        if len(raw) > MAX_PREF_BYTES:
            raise ValueError("Selection file too large")
        return Visibility.parse(json.loads(raw))
    except FileNotFoundError:
        return Visibility()


def save_visibility(path: Path, visibility: Visibility):
    # The state directory belongs to the unprivileged agent, not the Docker collector.
    fd, temp = tempfile.mkstemp(prefix=".docker-visibility-", dir=path.parent)
    try:
        with os.fdopen(fd, "w") as fp:
            os.fchmod(fp.fileno(), 0o600)
            json.dump(visibility.to_dict(), fp, separators=(",", ":"))
            fp.flush()
            os.fsync(fp.fileno())
        os.replace(temp, path)
        dirfd = os.open(path.parent, os.O_RDONLY | os.O_DIRECTORY)
        try:
            os.fsync(dirfd)
        finally:
            os.close(dirfd)
    finally:
        Path(temp).unlink(missing_ok=True)


def validate_selection_request(data, limit, now):
    if not isinstance(data, dict) or type(data.get("v")) is not int or data["v"] != 1:
        return None, None, "Invalid selection protocol"
    rid = data.get("id")
    if not isinstance(rid, str) or not REQUEST_ID.fullmatch(rid):
        return None, None, "Invalid request ID"
    expires = data.get("expires")
    if type(expires) is not int or not now <= expires <= now + 60:
        return rid, None, "Expired selection request"
    try:
        return rid, Visibility.parse(data, limit), None
    except ValueError as exc:
        return rid, None, str(exc)
