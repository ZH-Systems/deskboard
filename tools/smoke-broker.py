"""End-to-end smoke test for a freshly bootstrapped, loopback-only CI broker."""
from pathlib import Path
import json
import queue
import subprocess
import sys
import tempfile
import threading
import time
import uuid
import paho.mqtt.client as mqtt

ROOT = "zatch/v1/agents/"
BASE = Path(__file__).resolve().parents[1]
DEVICE = "zatch/v1/device/"
sys.path.insert(0, str(BASE/"linux"))
from docker_snapshot import collect
BROKER = BASE / "broker"
creds = dict(line.split("=", 1) for line in (BROKER / "secrets/credentials.env").read_text().splitlines())
ca = str(BROKER / "secrets/ca.crt")
received = queue.Queue()
clients = []

def client_for(user, password, client_id, topics=(), expected=True):
    connected = threading.Event()
    subscribed = threading.Event()
    outcome = []
    c = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id=client_id)
    c.username_pw_set(user, password)
    c.tls_set(ca_certs=ca)
    def on_connect(client, userdata, flags, code, properties):
        outcome.append(not code.is_failure)
        connected.set()
        if not code.is_failure and topics:
            client.subscribe([(topic, 1) for topic in topics])
    def on_subscribe(client, userdata, mid, codes, properties):
        if any(code.is_failure for code in codes):
            return
        subscribed.set()
    def on_message(client, userdata, msg):
        try:
            received.put((msg.topic, json.loads(msg.payload)))
        except (UnicodeError, ValueError):
            return
    c.on_connect = on_connect
    c.on_subscribe = on_subscribe
    c.on_message = on_message
    deadline = time.monotonic() + 30
    while True:
        try:
            c.connect("127.0.0.1", 8883, 20)
            break
        except (OSError, ConnectionError):
            if time.monotonic() >= deadline:
                raise
            time.sleep(1)
    c.loop_start()
    clients.append(c)
    assert connected.wait(10), f"Missing MQTT CONNACK for {user}"
    assert outcome[0] == expected, f"Unexpected authentication result for {user}"
    if expected and topics:
        assert subscribed.wait(10), f"Subscription not acknowledged for {user}"
    return c

def wait_for(topic, predicate, timeout=30):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            name, data = received.get(timeout=max(.01, deadline-time.monotonic()))
        except queue.Empty:
            break
        if name == topic and predicate(data):
            return data
    raise AssertionError(f"Did not receive expected {topic}")

def main():
    agent = None
    try:
        client_for("display", "intentionally-invalid-password", "smoke-bad-password", expected=False)
        print("Invalid credentials rejected", flush=True)
        display = client_for("display", creds["display"], "smoke-display", [ROOT+"+/status",ROOT+"+/metrics",ROOT+"+/results",ROOT+"+/notifications",ROOT+"+/services",DEVICE+"ota/request"])
        win = client_for("windows", creds["windows"], "smoke-windows", [DEVICE+"status",DEVICE+"ota/result"])
        win.publish(ROOT+"windows/notifications", json.dumps({"v":1,"id":"smoke-notification","app":"Test","title":"Test notification","body":"","ts":int(time.time())}),qos=1).wait_for_publish(timeout=5)
        wait_for(ROOT+"windows/notifications",lambda data:data.get("id")=="smoke-notification")
        print("Windows-shaped notification delivered to display", flush=True)
        # Verify real CLI formats against the running broker container, not just fixtures.
        real_items,_=collect()
        running=[row for row in real_items if "mqtt" in row["name"] and row["state"]=="running"]
        assert running and all(isinstance(r["cpu_percent"],(int,float)) and
                               isinstance(r["memory_bytes"],(int,float)) and
                               isinstance(r["storage_bytes"],int) for r in running),real_items
        print("Docker CLI CPU/RAM/writable-layer metrics parsed",flush=True)
        # Exercise both allowed OTA directions and reject publication by the wrong identities.
        request_id=uuid.uuid4().hex
        request={"v":1,"id":request_id,"elf_sha256":"a"*64,"expires":int(time.time())+45}
        win.publish(DEVICE+"ota/request",json.dumps(request),qos=1).wait_for_publish(timeout=5)
        wait_for(DEVICE+"ota/request",lambda d:d==request)
        report={"v":1,"ts":int(time.time()),"version":"ci-test","elf_sha256":"a"*64,
                "slot":"ota_1","verified":True,"busy":False}
        display.publish(DEVICE+"status",json.dumps(report),qos=1,retain=True).wait_for_publish(timeout=5)
        wait_for(DEVICE+"status",lambda d:d==report)
        display.publish(DEVICE+"ota/result",json.dumps({"v":1,"ts":int(time.time()),"id":request_id,
                                                        "state":"accepted","message":"test"}),qos=1).wait_for_publish(timeout=5)
        wait_for(DEVICE+"ota/result",lambda d:d.get("id")==request_id)
        def blocked(client,topic,data):
            marker=uuid.uuid4().hex
            client.publish(topic,json.dumps({**data,"marker":marker}),qos=1).wait_for_publish(timeout=5)
            try:wait_for(topic,lambda d:d.get("marker")==marker,timeout=1)
            except AssertionError:return
            raise AssertionError("Broker allowed unauthorized device publication")
        blocked(win,DEVICE+"status",report)
        blocked(display,DEVICE+"ota/request",request)
        linux_test=client_for("linux",creds["linux"],"smoke-linux-acl")
        blocked(linux_test,DEVICE+"ota/request",request)
        blocked(linux_test,DEVICE+"ota/result",{"v":1,"id":request_id})
        print("Remote OTA MQTT directions and identity separation passed",flush=True)
        with tempfile.TemporaryDirectory() as d:
            snapshot=Path(d)/"snapshot.json"
            expected_services=[{"id":"test-db","name":"test-db","state":"healthy","kind":"docker",
                                "cpu_percent":120.5,"memory_bytes":102400,"memory_limit_bytes":1048576,
                                "memory_percent":9.8,"storage_bytes":1250},
                               {"id":"test-worker","name":"test-worker","state":"exited"}]
            snapshot.write_text(json.dumps({"ts":time.time(),"ok":True,"items":expected_services}))
            config = {
                "broker":"127.0.0.1", "port":8883, "username":"linux", "password":creds["linux"],
                "ca_file":ca, "interval_seconds":2, "docker_enabled":False,
                "docker_restart_allowlist":[], "health_checks":[], "docker_snapshot_file":str(snapshot)
            }
            p = Path(d)/"config.json"
            p.write_text(json.dumps(config))
            p.chmod(0o600)
            agent=subprocess.Popen([sys.executable,str(BASE/"linux/agent.py"),"--config",str(p)])
            wait_for(ROOT+"linux/status",lambda data:data.get("online") is True)
            metric=wait_for(ROOT+"linux/metrics",lambda data:data.get("v")==1 and isinstance(data.get("cpu"),(int,float)))
            assert 0<=metric["cpu"]<=100 and 0<=metric["ram"]<=100
            print("Real Linux agent metrics delivered", flush=True)
            inventory=wait_for(ROOT+"linux/services", lambda d:d.get("docker_monitoring")=="enabled")
            assert inventory["items"]==expected_services,inventory
            print("Real Linux agent forwarded read-only container inventory", flush=True)
            cmd=str(uuid.uuid4())
            display.publish(ROOT+"linux/commands",json.dumps({"v":1,"id":cmd,"action":"refresh","expires":int(time.time())+25}),qos=1).wait_for_publish(timeout=5)
            result=wait_for(ROOT+"linux/results",lambda data:data.get("id")==cmd)
            assert result.get("ok") is True, result
            print("Allowed refresh command completed", flush=True)
            cmd=str(uuid.uuid4())
            display.publish(ROOT+"linux/commands",json.dumps({"v":1,"id":cmd,"action":"unconfigured","expires":int(time.time())+25}),qos=1).wait_for_publish(timeout=5)
            result=wait_for(ROOT+"linux/results",lambda data:data.get("id")==cmd)
            assert result.get("ok") is False, result
            print("Unconfigured command rejected", flush=True)
            cmd=str(uuid.uuid4())
            display.publish(ROOT+"linux/commands",json.dumps({"v":1,"id":cmd,"action":"restart.test-db","expires":int(time.time())+25}),qos=1).wait_for_publish(timeout=5)
            result=wait_for(ROOT+"linux/results",lambda data:data.get("id")==cmd)
            assert result.get("ok") is False,result
            print("Read-only container mode rejected restart command",flush=True)
            # A Windows identity cannot forge Linux status. MQTT v3 may acknowledge
            # an unauthorized QoS1 publish without delivering it.
            win.publish(ROOT+"linux/status",json.dumps({"v":1,"online":False,"marker":"forged"}),qos=1).wait_for_publish(timeout=5)
            try:
                wait_for(ROOT+"linux/status",lambda data:data.get("marker")=="forged",timeout=2)
            except AssertionError:
                pass
            else:
                raise AssertionError("Broker allowed cross-agent status forgery")
            print("Broker ACL blocked cross-agent publication", flush=True)
            agent.terminate()
            assert agent.wait(timeout=10)==0
            agent=None
            wait_for(ROOT+"linux/status",lambda data:data.get("online") is False)
            print("Linux agent published offline status on shutdown", flush=True)
        print("Broker integration smoke test successful", flush=True)
    finally:
        if agent is not None:
            agent.terminate()
            try:
                agent.wait(timeout=10)
            except subprocess.TimeoutExpired:
                agent.kill(); agent.wait()
        for c in clients:
            c.disconnect()
            c.loop_stop()

if __name__=="__main__":
    main()
