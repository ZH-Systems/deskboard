import sys
import unittest
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from protocol import validate_command

class ProtocolTests(unittest.TestCase):
    def setUp(self):
        self.base={"v":1,"id":"abc","action":"refresh","expires":1020}
    def check(self,changes=None,seen=None):
        return validate_command(self.base| (changes or {}), {"refresh":1},seen or {},1000)
    def test_valid(self): self.assertEqual(self.check(),("abc",None))
    def test_invalid_version(self): self.assertEqual(self.check({"v":2})[0],None)
    def test_boolean_version(self): self.assertIsNone(self.check({"v":True})[0])
    def test_expired(self): self.assertIsNotNone(self.check({"expires":999})[1])
    def test_future(self): self.assertIsNotNone(self.check({"expires":2000})[1])
    def test_float(self): self.assertIsNotNone(self.check({"expires":1020.5})[1])
    def test_unknown(self): self.assertEqual(self.check({"action":"shell"}),("abc","action not allowed"))
    def test_replay(self): self.assertEqual(self.check(seen={"abc":1200}),("abc","duplicate"))
    def test_bad_id(self): self.assertIsNone(self.check({"id":"../../x"})[0])
    def test_retained_not_in_protocol(self): self.assertEqual(self.check(),("abc",None))
if __name__=="__main__": unittest.main()
