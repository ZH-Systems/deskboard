using System.Text.Json;
using ZatchBridge;

static void Check(bool assertion,string name){if(!assertion)throw new Exception(name);}
long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
var names=Enumerable.Range(0,128).Select(i=>$"container-{i:000}").ToArray();
var json=JsonSerializer.Serialize(new{v=1,ts=now,docker_monitoring="enabled",containers=names,
    mode="selected",selected=new[]{"container-127","missing"},limit=32,visible=1,inventory_capped=true});
var catalog=JsonSerializer.Deserialize<DockerCatalog>(json)!;
Check(catalog.Fresh&&catalog.Containers.Length==128,"Expanded catalog");
Check(new DockerSelection("selected",["container-127","missing"]).Valid(32),"Select beyond first 32 and missing name");
Check(new DockerSelection("selected",[]).Valid(32),"Hide all");
Check(new DockerSelection("all",[]).Valid(32),"Automatic mode");
Check(!new DockerSelection("all",["a"]).Valid(32),"All cannot have names");
Check(!new DockerSelection("selected",["a","a"]).Valid(32),"Duplicate rejected");
Check(!new DockerSelection("selected",["bad;command"]).Valid(32),"Injection rejected");
Check(!new DockerSelection("selected",names[..33]).Valid(32),"Display cap");
Check(!new DockerSelection("selected",["a","b"]).Valid(1),"Health reservation");
catalog.Ts=now-100;
Check(!catalog.Fresh,"Stale report rejected");
catalog.Ts=now;
catalog.Containers=names.Concat(["extra"]).ToArray();
Check(!catalog.Valid,"Oversized catalog rejected");
Console.WriteLine("PASS: Docker catalog, selection validation, display limits and freshness");
