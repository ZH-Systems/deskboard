import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from docker_snapshot import collect, read_snapshot, write_snapshot, byte_size, percent, DOCKER, MAX_INVENTORY, MAX_SNAPSHOT_BYTES

A, B, C = "a"*64, "b"*64, "c"*64
INVENTORY = [
    {"ID": B, "Names": "zeta", "State": "exited"},
    {"ID": A, "Names": "alpha", "State": "running", "Status": "Up 2 hours (healthy)"},
]
STATS = [{"ID": A, "CPUPerc": "123.45%", "MemUsage": "128MiB / 4GiB", "MemPerc": "3.125%"}]
SIZES = [{"ID": A, "Size": "1.25MB (virtual 300MB)"}, {"ID": B, "Size": "0B (virtual 123MB)"}]


def output(rows):
    return subprocess.CompletedProcess([], 0, "\n".join(json.dumps(row) for row in rows), "")


class SnapshotTests(unittest.TestCase):
    def test_fixed_inventory_stats_and_storage_commands(self):
        with patch("docker_snapshot.subprocess.run", side_effect=[output(INVENTORY), output(STATS), output(SIZES)]) as run:
            items, cache=collect(now=100)
        self.assertEqual([row["name"] for row in items], ["alpha", "zeta"])
        self.assertEqual([row["state"] for row in items], ["healthy", "exited"])
        self.assertEqual(items[0], {"id":"alpha","name":"alpha","state":"healthy","kind":"docker",
                                  "cpu_percent":123.5,"memory_bytes":128*1024**2,"memory_limit_bytes":4*1024**3,
                                  "memory_percent":3.1,"storage_bytes":1250000})
        self.assertIsNone(items[1]["cpu_percent"])
        self.assertEqual(items[1]["storage_bytes"],0)
        self.assertEqual(cache["sizes"][A],1250000)
        self.assertEqual([call.args[0] for call in run.call_args_list], [
            DOCKER+["ps","-a","--no-trunc","--format","{{json .}}"],
            DOCKER+["stats","--no-stream","--no-trunc","--format","{{json .}}"],
            DOCKER+["ps","-a","--no-trunc","--size","--format","{{json .}}"],
        ])

    def test_inventory_beyond_old_display_limit(self):
        inventory=[{"ID":f"{i:064x}","Names":f"container-{i:03}","State":"running"}
                   for i in range(MAX_INVENTORY+4)]
        with patch("docker_snapshot.subprocess.run",side_effect=[output(inventory),output([]),output([])]):
            items,_=collect(now=100)
        self.assertEqual(len(items),MAX_INVENTORY)
        self.assertEqual(items[-1]["name"],"container-127")
        with tempfile.TemporaryDirectory() as d:
            path=Path(d)/"containers.json"
            write_snapshot(path,{"ts":100,"ok":True,"items":items})
            self.assertEqual(read_snapshot(str(path),now=110),(items,"enabled"))
            path.write_bytes(b"x"*(MAX_SNAPSHOT_BYTES+1))
            self.assertEqual(read_snapshot(str(path),now=110),([],"unavailable"))

    def test_storage_cache_and_replaced_container(self):
        cache={"attempt":100,"ts":100,"sizes":{A:1000}}
        replaced=[{"ID":C,"Names":"alpha","State":"running"}]
        with patch("docker_snapshot.subprocess.run",side_effect=[output(replaced),output([])]) as run:
            items,_=collect(cache,now=110)
        self.assertIsNone(items[0]["storage_bytes"])
        self.assertEqual(run.call_count,2)
        with patch("docker_snapshot.subprocess.run",side_effect=[output(INVENTORY),output(STATS),
                subprocess.TimeoutExpired("docker",8)]):
            items,cache=collect(cache,now=170)
        self.assertEqual(cache["attempt"],170)
        self.assertEqual(items[0]["storage_bytes"],1000)
        with patch("docker_snapshot.subprocess.run",side_effect=[output(INVENTORY),output(STATS)]):
            items,_=collect(cache,now=221)
        self.assertIsNone(items[0]["storage_bytes"])

    def test_stats_failure_keeps_inventory(self):
        with patch("docker_snapshot.subprocess.run",side_effect=[output(INVENTORY),
                subprocess.TimeoutExpired("docker",5),output(SIZES)]):
            items,_=collect(now=100)
        self.assertEqual(items[0]["state"],"healthy")
        self.assertIsNone(items[0]["cpu_percent"])
        self.assertEqual(items[0]["storage_bytes"],1250000)

    def test_units(self):
        for string,expected in [("0B",0),("3.5kB",3500),("1.5 GiB",1610612736),
                                ("1.3MB",1300000),("--",None),("NaNB",None),("-1MB",None),("1EB",None)]:
            self.assertEqual(byte_size(string),expected)
        for string,expected in [("125%",125),("0.0%",0),("NaN%",None),("inf%",None),("-1%",None)]:
            self.assertEqual(percent(string),expected)

    def test_fresh_snapshot_and_permissions(self):
        with tempfile.TemporaryDirectory() as d:
            path=Path(d)/"containers.json"
            items=[{"name":"caddy","id":"caddy","state":"running","kind":"docker","cpu_percent":4.1,
                    "memory_bytes":1000,"memory_limit_bytes":2000,"memory_percent":50,"storage_bytes":123}]
            write_snapshot(path, {"ts": 100, "ok": True, "items": items})
            self.assertEqual(path.stat().st_mode & 0o777, 0o640)
            self.assertEqual(read_snapshot(str(path), now=110), (items, "enabled"))
            self.assertEqual(read_snapshot(str(path), now=131), ([], "unavailable"))
            self.assertEqual(read_snapshot(str(path), now=90), ([], "unavailable"))
            write_snapshot(path, {"ts": 100, "ok": False, "items": items})
            self.assertEqual(read_snapshot(str(path), now=110), ([], "unavailable"))

    def test_old_and_invalid_metric_fields(self):
        with tempfile.TemporaryDirectory() as d:
            path=Path(d)/"containers.json"
            old={"name":"caddy","id":"caddy","state":"running"}
            write_snapshot(path,{"ts":100,"ok":True,"items":[old]})
            self.assertEqual(read_snapshot(str(path),now=110),([old],"enabled"))
            item={**old,"cpu_percent":True,"memory_bytes":-5,"storage_bytes":"bad"}
            write_snapshot(path,{"ts":100,"ok":True,"items":[item]})
            self.assertEqual(read_snapshot(str(path),now=110),([{**old,"cpu_percent":None,"memory_bytes":None,"storage_bytes":None}],"enabled"))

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
