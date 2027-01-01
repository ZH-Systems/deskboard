using ZatchBridge;

string root=Path.Combine(Path.GetTempPath(),"deskboard-idf-test-"+Guid.NewGuid().ToString("N"));
string framework=Path.Combine(root,"framework");
string tools=Path.Combine(root,"tools");
Directory.CreateDirectory(framework);
File.WriteAllText(Path.Combine(framework,"version.txt"),"v5.5.7\n");
string Env(string name,string? version,bool executable=true)
{
    string dir=Path.Combine(tools,"python_env",name);
    Directory.CreateDirectory(Path.Combine(dir,"Scripts"));
    if(executable)File.WriteAllText(Path.Combine(dir,"Scripts","python.exe"),"fixture");
    if(version!=null)File.WriteAllText(Path.Combine(dir,"idf_version.txt"),version);
    return dir;
}
void Equal(string expected,string actual)
{
    if(expected!=actual)throw new Exception($"Expected {expected}; got {actual}");
}
void Rejected(Action action)
{
    try{action();}catch(InvalidDataException){return;}
    throw new Exception("Expected InvalidDataException");
}
try
{
    var actual=Env("idf5.5_py3.11_env","5.5");
    var missing=Env("idf5.5_py3.13_env","5.5",false);
    var old=Env("idf5.3_py3.12_env","5.3");
    Env("idf5.5_py3.10_env","5.3"); // mismatched marker, despite directory name
    Equal("5.5",IdfEnvironment.ReadVersion(framework));
    Equal(actual,IdfEnvironment.Resolve(framework,tools,"",missing));
    Equal(actual,IdfEnvironment.Resolve(framework,tools,"",old));
    Rejected(()=>IdfEnvironment.Resolve(framework,tools,missing,null));
    Rejected(()=>IdfEnvironment.Resolve(framework,tools,old,null));
    var second=Env("idf5.5_py3.12_env",null);
    Rejected(()=>IdfEnvironment.Resolve(framework,tools,"",null));
    Equal(second,IdfEnvironment.Resolve(framework,tools,second,actual));
    Equal(actual,IdfEnvironment.Resolve(framework,tools,"",actual));
    File.Delete(Path.Combine(framework,"version.txt"));
    string header=Path.Combine(framework,"components","esp_common","include");
    Directory.CreateDirectory(header);
    File.WriteAllText(Path.Combine(header,"esp_idf_version.h"),"#define ESP_IDF_VERSION_MAJOR 5\n#define ESP_IDF_VERSION_MINOR 5\n");
    Equal("5.5",IdfEnvironment.ReadVersion(framework));
    Console.WriteLine("ESP-IDF environment resolution checks passed.");
}
finally { Directory.Delete(root,true); }
