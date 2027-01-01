import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from docker_visibility import Visibility, read_visibility, save_visibility, validate_selection_request, filter_services
from docker_snapshot import MAX_INVENTORY, display_name


def containers(n=40):
    return [{"id": f"container-{i:03}", "name": f"container-{i:03}", "state": "running",
             "kind": "docker", "cpu_percent": i, "memory_bytes": i * 1000} for i in range(n)]


class VisibilityTests(unittest.TestCase):
    def test_select_beyond_display_cap_and_preserve_health_checks(self):
        rows=containers()
        items,catalog=filter_services(rows,"enabled",Visibility("selected",("container-039","container-002")),1)
        self.assertEqual(items,[rows[2],rows[39]])
        self.assertEqual(catalog["docker_monitoring"],"enabled")
        self.assertEqual(catalog["containers"],[r["name"] for r in rows])
        self.assertEqual(catalog["limit"],31)
        self.assertEqual(catalog["visible"],2)
        self.assertEqual(catalog["selected"],["container-039","container-002"])
        all_items,_=filter_services(rows,"enabled",Visibility(),1)
        self.assertEqual(all_items,rows[:31])
        empty_items,_=filter_services(rows,"enabled",Visibility("selected"),1)
        self.assertEqual(empty_items,[])

    def test_durable_selection_reset_and_invalid_file(self):
        with tempfile.TemporaryDirectory() as directory:
            path=Path(directory)/"docker-visibility.json"
            self.assertEqual(read_visibility(path),Visibility())
            selection=Visibility("selected",("caddy","database","currently-missing"))
            save_visibility(path,selection)
            self.assertEqual(read_visibility(path),selection)
            self.assertEqual(path.stat().st_mode&0o777,0o600)
            save_visibility(path,Visibility("selected"))
            self.assertEqual(read_visibility(path),Visibility("selected"))
            save_visibility(path,Visibility())
            self.assertEqual(read_visibility(path),Visibility())
            self.assertEqual(list(Path(directory).iterdir()),[path])
            path.write_text("bad")
            with self.assertRaises(ValueError):read_visibility(path)

    def test_validate_requests(self):
        valid={"v":1,"id":"a"*32,"expires":125,"mode":"selected","names":["caddy","db"]}
        self.assertEqual(validate_selection_request(valid,32,100),("a"*32,Visibility("selected",("caddy","db")),None))
        for invalid in (
            {"names":["bad;command"]},{"names":["../path"]},{"names":["a","a"]},{"names":"caddy"},
            {"names":["x"*64]},{"names":list(str(i) for i in range(33))},{"mode":"all"},
            {"mode":"unexpected"},{"expires":99},{"expires":161},{"expires":True},{"v":True},{"id":None},
        ):
            with self.subTest(invalid=invalid):
                self.assertIsNotNone(validate_selection_request({**valid,**invalid},32,100)[2])
        self.assertIsNotNone(validate_selection_request(valid,1,100)[2])
        self.assertIsNone(validate_selection_request({**valid,"mode":"all","names":[]},0,100)[2])

    def test_inventory_is_bounded_and_missing_names_retained(self):
        rows=containers(MAX_INVENTORY)
        items,catalog=filter_services(rows,"enabled",Visibility("selected",("missing","container-127")),0)
        self.assertEqual(items,[rows[-1]])
        self.assertEqual(catalog["selected"],["missing","container-127"])
        self.assertTrue(catalog["inventory_capped"])
        # Worst-case ASCII names + selected list fit both bridge/broker packet limits.
        rows=[{**row,"id":f"{index:03}"+"x"*60,"name":f"{index:03}"+"x"*60} for index,row in enumerate(rows)]
        _,catalog=filter_services(rows,"enabled",Visibility("selected",tuple(r["name"] for r in rows[:32])),0)
        self.assertLess(len(json.dumps({"v":1,"ts":1,**catalog},separators=(",",":")).encode()),12288)

    def test_unavailable_inventory_preserves_selection(self):
        items,catalog=filter_services([],"unavailable",Visibility("selected",("db",)),0)
        self.assertEqual(items,[])
        self.assertEqual(catalog["docker_monitoring"],"unavailable")
        self.assertEqual(catalog["selected"],["db"])

    def test_long_container_names_stable_unique_and_bounded(self):
        self.assertEqual(display_name("caddy"),"caddy")
        self.assertIsNone(display_name("a/b"))
        a,b="x"*80+"a","x"*80+"b"
        self.assertEqual(len(display_name(a)),63)
        self.assertNotEqual(display_name(a),display_name(b))
        self.assertEqual(display_name(a),display_name(a))


if __name__=="__main__":unittest.main()
