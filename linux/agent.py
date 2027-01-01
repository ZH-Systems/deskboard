#!/usr/bin/env python3
import argparse
import json
import logging
import queue
import re
import signal
import subprocess
import threading
import time
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from urllib.parse import urlsplit
from pathlib import Path

import paho.mqtt.client as mqtt
import psutil
from protocol import validate_command
from docker_snapshot import read_snapshot, display_name, MAX_INVENTORY
from docker_visibility import (DISPLAY_LIMIT, Visibility, read_visibility,
                               save_visibility, validate_selection_request, filter_services)

ROOT = "zatch/v1/agents/linux/"
LOG = logging.getLogger("zatch")
CONTAINER = re.compile(r"^[A-Za-z0-9][A-Za-z0-9_.-]{0,62}$")

def load_config(path):
    c = json.loads(Path(path).read_text())
    if c.get("username") != "linux" or not c.get("password") or c["password"] == "REPLACE_ME":
        raise ValueError("configure the linux broker credentials")
    if not c.get("broker") or not Path(c["ca_file"]).is_file():
        raise ValueError("configure broker and valid CA file")
    c["interval_seconds"] = max(2, min(60, int(c.get("interval_seconds", 5))))
    c["docker_restart_allowlist"] = c.get("docker_restart_allowlist", [])
    if any(not CONTAINER.fullmatch(x) for x in c["docker_restart_allowlist"]):
        raise ValueError("invalid container allowlist")
    checks=c.get("health_checks",[])
    if not isinstance(checks,list) or len(checks)>8:
        raise ValueError("configure no more than 8 health checks")
    for check in checks:
        if not isinstance(check,dict) or not CONTAINER.fullmatch(check.get("id","")):
            raise ValueError("invalid health-check ID")
        u=urlsplit(check.get("url",""))
        if u.scheme not in ("https","http") or not u.hostname or u.username or u.password:
            raise ValueError("health-check URL must be HTTP(S), without embedded credentials")
        if not isinstance(check.get("name"),str) or not 1<=len(check["name"])<=63:
            raise ValueError("invalid health-check name")
    c["health_checks"]=checks
    return c

def get_metrics(previous):
    now = time.monotonic()
    net = psutil.net_io_counters()
    elapsed = max(.1, now - previous[0]) if previous else 1
    rx = max(0, (net.bytes_recv - previous[1]) / elapsed) if previous else 0
    tx = max(0, (net.bytes_sent - previous[2]) / elapsed) if previous else 0
    temps = getattr(psutil, "sensors_temperatures", lambda: {})()
    values = [x.current for entries in temps.values() for x in entries if x.current is not None]
    gpu = None
    try:
        out = subprocess.run(["nvidia-smi", "--query-gpu=utilization.gpu", "--format=csv,noheader,nounits"], capture_output=True,text=True,timeout=2,check=True)
        gpu = int(out.stdout.splitlines()[0].strip())
    except (OSError, subprocess.SubprocessError, ValueError, IndexError):
        pass
    data = {"cpu":round(psutil.cpu_percent(),1),"ram":round(psutil.virtual_memory().percent,1),
            "disk":round(psutil.disk_usage("/").percent,1),"gpu":gpu,
            "temperature":round(max(values),1) if values else None,
            "rx_bps":round(rx),"tx_bps":round(tx),"uptime":round(time.time()-psutil.boot_time())}
    return data, (now,net.bytes_recv,net.bytes_sent)

def services(enabled):
    if not enabled:
        return [], "disabled"
    try:
        p = subprocess.run(["docker","ps","-a","--format","{{json .}}"], capture_output=True,text=True,check=True,timeout=5)
        items=[]
        for x in (json.loads(l) for l in p.stdout.splitlines()):
            name=display_name(x["Names"])
            if name:
                items.append({"id":name,"name":name,"state":x["State"][:23],"kind":"docker"})
        return sorted(items,key=lambda x:(x["name"].casefold(),x["name"]))[:MAX_INVENTORY], "enabled"
    except (OSError, subprocess.SubprocessError, ValueError, KeyError):
        LOG.warning("Docker status unavailable")
        return [], "unavailable"

def health_service(check):
    state="down"
    try:
        req=urllib.request.Request(check["url"],method="GET",headers={"User-Agent":"Zatch-Health/1"})
        with urllib.request.urlopen(req,timeout=2) as response:
            if 200<=response.status<400: state="up"
    except (OSError,ValueError):
        pass
    return {"id":check["id"],"name":check["name"],"state":state,"kind":"health"}

def all_services(config, visibility=Visibility()):
    if config.get("docker_snapshot_file"):
        result, state=read_snapshot(config["docker_snapshot_file"])
    else:
        result, state=services(config.get("docker_enabled"))
    # Keep health checks regardless of Docker visibility or inventory size.
    checks=config["health_checks"]
    visible,catalog=filter_services(result,state,visibility,len(checks))
    if checks:
        with ThreadPoolExecutor(max_workers=4) as ex:
            visible.extend(ex.map(health_service,checks))
    return visible, state, catalog

class Agent:
    def __init__(self,c,visibility_file=Path("/var/lib/zatch/docker-visibility.json")):
        self.c = c
        self.visibility_file=Path(visibility_file)
        try:
            self.visibility=read_visibility(self.visibility_file)
        except (OSError,ValueError,TypeError):
            # A corrupted explicit filter must not suddenly reveal every row.
            LOG.warning("Invalid Docker visibility file; showing no Docker containers until changed")
            self.visibility=Visibility("selected")
        self.visibility_seen={}
        self.stop = threading.Event()
        self.commands = queue.Queue(maxsize=32)
        self.seen = {}
        self.actions = {"refresh": ("Refresh metrics", None)}
        if c.get("docker_enabled"):
            self.actions.update({"restart."+n: ("Restart "+n,n) for n in c["docker_restart_allowlist"]})
        self.client = mqtt.Client(mqtt.CallbackAPIVersion.VERSION2, client_id="zatch-linux")
        self.client.username_pw_set(c["username"], c["password"])
        self.client.tls_set(ca_certs=c["ca_file"])
        self.client.tls_insecure_set(False)
        self.client.reconnect_delay_set(min_delay=1,max_delay=30)
        self.client.will_set(ROOT+"status", json.dumps({"v":1,"online":False}),qos=1,retain=True)
        self.client.on_connect = self.connected
        self.client.on_message = self.message

    def publish(self, kind, data, retain=False):
        if self.client.is_connected():
            return self.client.publish(ROOT+kind,json.dumps({"v":1,"ts":int(time.time()),**data},separators=(",",":")),qos=1,retain=retain)

    def connected(self, client, userdata, flags, reason_code, properties):
        if reason_code.is_failure:
            LOG.error("Broker rejected connection: %s",reason_code)
            return
        client.subscribe([(ROOT+"commands",1),(ROOT+"docker/selection/set",1)])
        self.publish("status",{"online":True,"name":"Linux server"},True)
        self.publish("actions",{"items":[{"id":k,"label":v[0],"confirm":v[1] is not None} for k,v in self.actions.items()]},True)
        LOG.info("Connected")

    def message(self, client, userdata, msg):
        if msg.retain or len(msg.payload)>4096 or msg.topic not in (ROOT+"commands",ROOT+"docker/selection/set"):
            return
        try:
            self.commands.put_nowait((msg.topic,json.loads(msg.payload)))
        except (ValueError,queue.Full):
            LOG.warning("Dropped malformed or overflow command")

    def handle_visibility(self, data):
        now=int(time.time())
        self.visibility_seen={key:expiry for key,expiry in self.visibility_seen.items() if expiry>=now}
        rid, selection, error=validate_selection_request(data,DISPLAY_LIMIT-len(self.c["health_checks"]),now)
        if rid is None or rid in self.visibility_seen:
            return
        if len(self.visibility_seen)>=256:
            self.publish("docker/selection/result",{"id":rid,"ok":False,"message":"Too many recent requests"})
            return
        self.visibility_seen[rid]=now+60
        if error is None:
            try:
                save_visibility(self.visibility_file,selection)
                self.visibility=selection
            except OSError:
                LOG.warning("Could not save Docker visibility selection")
                error="Could not save selection on Linux server"
        self.publish("docker/selection/result",{"id":rid,"ok":error is None,"message":error or "Selection saved"})

    def handle(self, command):
        now = int(time.time())
        self.seen = {k:t for k,t in self.seen.items() if t>=now}
        rid, error = validate_command(command,self.actions,self.seen,now)
        if error:
            if rid and error!="duplicate":
                self.publish("results",{"id":rid,"ok":False,"message":error})
            return
        self.seen[rid]=now+120
        container=self.actions[command["action"]][1]
        try:
            if container:
                subprocess.run(["docker","restart","--",container],check=True,timeout=30,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
            self.publish("results",{"id":rid,"ok":True,"message":"Completed"})
        except (OSError,subprocess.SubprocessError):
            self.publish("results",{"id":rid,"ok":False,"message":"Container operation failed"})

    def run(self):
        self.client.connect_async(self.c["broker"],int(self.c.get("port",8883)),keepalive=30)
        self.client.loop_start()
        prev=None
        next_poll=0
        try:
            while not self.stop.is_set():
                try:
                    topic,cmd=self.commands.get(timeout=.25)
                    if topic==ROOT+"docker/selection/set":
                        self.handle_visibility(cmd)
                    else:
                        self.handle(cmd)
                    next_poll=0
                except queue.Empty:
                    pass
                if time.monotonic() >= next_poll:
                    data,prev=get_metrics(prev)
                    self.publish("metrics",data,True)
                    items,docker_monitoring,catalog=all_services(self.c,self.visibility)
                    self.publish("services",{"items":items,"docker_monitoring":docker_monitoring},True)
                    self.publish("docker/catalog",catalog,True)
                    next_poll=time.monotonic()+self.c["interval_seconds"]
        finally:
            try:
                delivery=self.publish("status",{"online":False},True)
                if delivery: delivery.wait_for_publish(timeout=2)
            except (RuntimeError,ValueError):
                pass
            self.client.disconnect()
            self.client.loop_stop()

def main():
    p=argparse.ArgumentParser()
    p.add_argument("--config",required=True)
    p.add_argument("--visibility-file",type=Path,default=Path("/var/lib/zatch/docker-visibility.json"))
    args=p.parse_args()
    logging.basicConfig(level=logging.INFO)
    a=Agent(load_config(args.config),args.visibility_file)
    for sig in (signal.SIGTERM,signal.SIGINT):
        signal.signal(sig,lambda *_:a.stop.set())
    a.run()

if __name__=="__main__":
    main()
