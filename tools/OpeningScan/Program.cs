using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using helengine.demake.unreal3;

return MainRun(args);

static int MainRun(string[] args) {
    try {
        if(args.Length==2 && args[0]=="--prefix-review") return PrefixReview.Run(args[1]);
        if(args.Length==1 && args[0]=="--prefix-self-test") return PrefixReview.Test();
        if(args.Length==1 && args[0]=="--self-test") { SelfTest(); return 0; }
        if(args.Length==2 && args[0]=="--summary") { Summary(args[1]); return 0; }
        if(args.Length!=1) throw new ArgumentException("Usage: OpeningScan <configuration.json> | --self-test | --prefix-review <settings.json> | --prefix-self-test");
        var config=JsonSerializer.Deserialize<Config>(File.ReadAllText(args[0]),JsonOptions())??throw new InvalidDataException("Empty configuration");
        if(File.Exists(config.Output)) throw new IOException("Output already exists; preserve prior reports.");
        var rows=ReadInventory(config.Inventory);
        var mapExtensions=config.MapExtensions??[".storm",".umap"];
        var packages=rows.Where(r=>r.Expected||mapExtensions.Contains(Path.GetExtension(r.File),StringComparer.OrdinalIgnoreCase)).ToArray();
        var maps=packages.Where(r=>mapExtensions.Contains(Path.GetExtension(r.File),StringComparer.OrdinalIgnoreCase)).ToArray();
        var unreadable=packages.Where(r=>r.Version is null).ToArray();
        var unknownCurrentChecks=unreadable.Select(row=>{try{ValidatePrefix(SafePath(config.Root,row.File),row);return new{row.File,status="prefix-and-size-unchanged",error=(string?)null};}catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException){return new{row.File,status="integrity-failure",error=(string?)e.Message};}}).ToArray();
        var selected=packages.Where(r=>config.PackagePatterns.Any(p=>Match(r.File,p))).ToArray();
        var results=new List<object>();int failed=0;
        foreach(var row in selected) {
            try {
                var path=SafePath(config.Root,row.File); ValidatePrefix(path,row);
                if(row.Version is null) throw new InvalidDataException("Unrecognized inventory signature; no decoding attempted.");
                if(new FileInfo(path).Length>config.MaxPackageBytes) throw new InvalidDataException("Package exceeds configured memory/read budget.");
                var data=File.ReadAllBytes(path);var package=new PropertyPackage(row.File,data);var table=package.Table;
                var dependencies=table.Imports.Where(i=>i.Parent==0 && i.Kind.Equals("Package",StringComparison.OrdinalIgnoreCase)).Select(i=>new {
                    importId=i.Id, package=i.Name, matches=packages.Where(p=>Path.GetFileNameWithoutExtension(p.File).Equals(i.Name,StringComparison.OrdinalIgnoreCase)).Select(p=>new {p.File,readableSignature=p.Version is not null}).ToArray()
                }).ToArray();
                var records=table.Exports.Where(e=>IsRelevant(e.Kind)).Select(e=>new {e.Id,e.Kind,e.Name,path=table.ObjectPath(e.Id),e.Parent,e.Class,e.Super,e.Archetype,e.Offset,e.Bytes,e.Sha256}).ToArray();
                var unknownNameCandidates=package.Names.Select((name,index)=>new{name,index}).Select(n=>new {nameIndex=n.index,n.name,matches=unreadable.Where(u=>Path.GetFileNameWithoutExtension(u.File).Equals(n.name,StringComparison.OrdinalIgnoreCase)).Select(u=>u.File).ToArray()}).Where(n=>n.matches.Length>0).ToArray();
                results.Add(new {row.File,status="tables-read",table.Sha256,table.ExpandedSha256,imports=table.Imports.Length,exports=table.Exports.Length,dependencies,records,unknownNameCandidates,
                    limits="Class and import metadata only; no event execution/order, property decoding, dynamic dependency closure or ten-minute timing claim."});
            } catch(Exception e) when(e is IOException or InvalidDataException or ArgumentException or OverflowException) { failed++;results.Add(new {row.File,status="blocked",error=e.Message}); }
        }
        var report=new {schema=1,game="Bulletstorm Full Clip Edition",steamAppId=501590,inventory=Path.GetFullPath(config.Inventory),inventorySha256=HashFile(config.Inventory),
            root=Path.GetFullPath(config.Root),expectedPackages=packages.Length,mapExtensionCandidateCount=maps.Length,unknownSignaturePackages=unreadable.Length,
            mapExtensionCandidates=maps.Select(x=>new{x.File,x.Bytes,signatureRecognized=x.Version is not null}),unknown=unreadable.Select(x=>new{x.File,x.Bytes,x.PrefixSha256}),unknownCurrentChecks,selected=selected.Length,failed,results,
            limits="Inventory is a historical snapshot. Only selected packages have their current prefix and size checked. No runtime, assets, video scenes or inferred chronological campaign order are produced."};
        using(var stream=new FileStream(config.Output,FileMode.CreateNew)) JsonSerializer.Serialize(stream,report,new JsonSerializerOptions{WriteIndented=true});
        Console.WriteLine($"packages={packages.Length} mapExtensionCandidates={maps.Length} unknown={unreadable.Length} selected={selected.Length} blocked={failed} report={Path.GetFullPath(config.Output)}");
        return failed>0||unknownCurrentChecks.Any(x=>x.status=="integrity-failure")||unreadable.Length>0||selected.Length==0?2:0;
    } catch(Exception e) {Console.Error.WriteLine(e.Message);return 1;}
}
static JsonSerializerOptions JsonOptions()=>new(){PropertyNameCaseInsensitive=true};
static void Summary(string path){
    using var d=JsonDocument.Parse(File.ReadAllText(path));
    if(d.RootElement.TryGetProperty("unknownCurrentChecks",out var checks))Console.WriteLine($"unknownSignatureCurrentChecks={checks.GetArrayLength()} integrityFailures={checks.EnumerateArray().Count(x=>x.GetProperty("status").GetString()=="integrity-failure")}");
    foreach(var r in d.RootElement.GetProperty("results").EnumerateArray()){
        var file=r.GetProperty("File").GetString();
        if(r.GetProperty("status").GetString()!="tables-read"){Console.WriteLine($"{file}: BLOCKED {r.GetProperty("error").GetString()}");continue;}
        var deps=r.GetProperty("dependencies").EnumerateArray().ToArray();
        var unknown=deps.Where(x=>x.GetProperty("matches").EnumerateArray().Any(m=>!m.GetProperty("readableSignature").GetBoolean())).ToArray();
        Console.WriteLine($"{file}: exports={r.GetProperty("exports")} relevant={r.GetProperty("records").GetArrayLength()} packageImports={deps.Length} unknownDependencies={unknown.Length} missing={deps.Count(x=>x.GetProperty("matches").GetArrayLength()==0)}");
        foreach(var u in unknown)Console.WriteLine($"  unknown import {u.GetProperty("importId")}: {u.GetProperty("package")}");
        if(r.TryGetProperty("unknownNameCandidates",out var candidates))foreach(var n in candidates.EnumerateArray())Console.WriteLine($"  NAME-ONLY candidate index={n.GetProperty("nameIndex")} name={n.GetProperty("name")}; no dependency or execution claim");
        foreach(var group in r.GetProperty("records").EnumerateArray().GroupBy(x=>x.GetProperty("Kind").GetString()).OrderByDescending(g=>g.Count()).Take(6))Console.WriteLine($"  {group.Key}: {group.Count()}");
    }
}
static InventoryRow[] ReadInventory(string path)=>File.ReadLines(path).Where(s=>!string.IsNullOrWhiteSpace(s)).Select(s=>JsonSerializer.Deserialize<InventoryRow>(s,JsonOptions())??throw new InvalidDataException("Empty inventory row")).ToArray();
static string HashFile(string path){using var s=File.OpenRead(path);return Convert.ToHexStringLower(SHA256.HashData(s));}
static bool Match(string text,string pattern)=>Regex.IsMatch(text,"^"+Regex.Escape(pattern).Replace("\\*",".*").Replace("\\?",".")+"$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
static bool IsRelevant(string kind)=>kind.StartsWith("Seq",StringComparison.OrdinalIgnoreCase)||kind.StartsWith("UISequence",StringComparison.OrdinalIgnoreCase)||kind.Contains("LevelStreaming",StringComparison.OrdinalIgnoreCase)||kind is "World" or "Level";
static string SafePath(string root,string relative){var fullRoot=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;var full=Path.GetFullPath(Path.Combine(root,relative));if(!full.StartsWith(fullRoot,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Inventory path escapes installation root");return full;}
static void ValidatePrefix(string path,InventoryRow row){using var s=File.OpenRead(path);CheckPrefix(s,row);}
static void CheckPrefix(Stream s,InventoryRow row){if(row.PrefixBytes<0||row.PrefixBytes>64)throw new InvalidDataException("Invalid inventory prefix length");if(s.Length!=row.Bytes)throw new InvalidDataException("Source size changed since inventory");var b=new byte[row.PrefixBytes];s.ReadExactly(b);if(PackageTable.Hash(b)!=row.PrefixSha256)throw new InvalidDataException("Source prefix changed since inventory");}
static void SelfTest(){
    void Check(bool ok,string message){if(!ok)throw new InvalidDataException("Test failed: "+message);}
    Check(Match("Maps/Start.umap","maps/*.umap"),"case-independent map selection");
    Check(!Match("Maps/Start.upk","*.umap"),"selection excludes non-maps");
    Check(IsRelevant("SeqAct_PlaySound")&&IsRelevant("Sequence")&&IsRelevant("LevelStreamingKismet")&&!IsRelevant("Texture2D"),"metadata classes");
    Check(SafePath(Environment.CurrentDirectory,"maps/a.umap").EndsWith("a.umap"),"contained path");
    bool rejected=false;try{SafePath(Environment.CurrentDirectory,"../escape");}catch(InvalidDataException){rejected=true;}Check(rejected,"path traversal rejected");
    var synthetic=new PackageTable("test.umap","",0,"",new[]{new PackageTable.Import(-1,"Package","Dependency",0,"Core")},new[]{new PackageTable.Export(1,"Sequence","Main",0,0,0,0,0,0,0,"")});
    Check(synthetic.ObjectPath(1)=="test.Main","harness export ancestry");Check(synthetic.ObjectPath(-1)=="Dependency","harness import ancestry");
    rejected=false;try{PackageTable.Open("unknown.upk",new byte[64]);}catch(InvalidDataException){rejected=true;}Check(rejected,"unknown signature rejected");
    var bytes=new byte[]{1,2,3,4,5,6,7,8};var row=new InventoryRow("sample",8,8,PackageTable.Hash(bytes),true,null);
    CheckPrefix(new MemoryStream(bytes),row);
    rejected=false;try{CheckPrefix(new MemoryStream(new byte[8]),row);}catch(InvalidDataException){rejected=true;}Check(rejected,"same-size source modification");
    rejected=false;try{CheckPrefix(new MemoryStream(new byte[7]),row);}catch(InvalidDataException){rejected=true;}Check(rejected,"source truncation");
    Check(!IsRelevant("AnimSequence"),"animation is not a sequence event");
    Console.WriteLine("12 synthetic checks passed; no game content used.");
}
sealed record Config(string Inventory,string Root,string Output,string[] PackagePatterns,long MaxPackageBytes=134217728,string[]? MapExtensions=null);
sealed record InventoryRow(string File,long Bytes,int PrefixBytes,string PrefixSha256,bool Expected,JsonElement? Version);
