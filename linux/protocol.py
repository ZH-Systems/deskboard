"""Validation for the shared MQTT command envelope."""
import re
import time

ID = re.compile(r"^[A-Za-z0-9_-]{1,64}$")
ACTION = re.compile(r"^[A-Za-z0-9_.-]{1,96}$")

def validate_command(data, allowed, seen, now=None):
    now = int(time.time()) if now is None else now
    if not isinstance(data, dict) or type(data.get("v")) is not int or data.get("v") != 1:
        return None, "invalid protocol"
    rid, action, expires = data.get("id"), data.get("action"), data.get("expires")
    if not isinstance(rid, str) or not ID.fullmatch(rid):
        return None, "invalid id"
    if not isinstance(action, str) or not ACTION.fullmatch(action):
        return rid, "invalid action"
    if type(expires) is not int or expires < now or expires > now + 60:
        return rid, "expired or invalid timestamp"
    if rid in seen:
        return rid, "duplicate"
    if action not in allowed:
        return rid, "action not allowed"
    return rid, None
