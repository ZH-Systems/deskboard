import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from docker_snapshot import collect, read_snapshot, write_snapshot


class SnapshotTests(unittest.TestCase):
    def test_collector_only_lists_containers(self):
        rows = [{"Names": "zeta", "State": "exited"}, {"Names": "alpha", "State": "running", "Status": "Up 2 hours (healthy)"}]
        output = "\n".join(json.dumps(row) for row in rows)
        with patch("docker_snapshot.subprocess.run", return_value=subprocess.CompletedProcess([], 0, output, "")) as run:
            items=collect()
            self.assertEqual([row["name"] for row in items], ["alpha", "zeta"])
            self.assertEqual([row["state"] for row in items], ["healthy", "exited"])
            self.assertEqual(run.call_args.args[0], ["/usr/bin/docker", "--host", "unix:///var/run/docker.sock",
                                                    "ps", "-a", "--format", "{{json .}}"])

    def test_fresh_snapshot_and_permissions(self):
        with tempfile.TemporaryDirectory() as d:
            path=Path(d)/"containers.json"
            items=[{"name":"caddy","id":"caddy","state":"running"}]
            write_snapshot(path, {"ts": 100, "ok": True, "items": items})
            self.assertEqual(path.stat().st_mode & 0o777, 0o640)
            self.assertEqual(read_snapshot(str(path), now=110), (items, "enabled"))
            self.assertEqual(read_snapshot(str(path), now=131), ([], "unavailable"))
            self.assertEqual(read_snapshot(str(path), now=90), ([], "unavailable"))
            write_snapshot(path, {"ts": 100, "ok": False, "items": items})
            self.assertEqual(read_snapshot(str(path), now=110), ([], "unavailable"))

    def test_invalid_or_missing_snapshot(self):
        with tempfile.TemporaryDirectory() as d:
            path=Path(d)/"containers.json"
            self.assertEqual(read_snapshot(str(path), now=110), ([], "unavailable"))
            for data in ("malformed", "null", '{"ok":true,"ts":100,"items":[1]}',
                         '{"ok":true,"ts":"100","items":[]}', "x"*32769):
                path.write_text(data)
                with self.subTest(data=data[:20]):
                    self.assertEqual(read_snapshot(str(path), now=110), ([], "unavailable"))


if __name__ == "__main__":
    unittest.main()
