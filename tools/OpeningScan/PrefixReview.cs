using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Bounded, read-only header observations. This never transforms or decodes a file.
static class PrefixReview {
    sealed record Settings(string Inventory,string Root,string Output,string[] ConfigFiles,string[]? DeclarationKeys=null);
    sealed record Row(string File,long Bytes,int PrefixBytes,string PrefixSha256,bool Expected,JsonElement? Version);
    sealed record Declaration(string File,string Sha256,int Line,string Section,string Operator,string Key,string Value);
    sealed record Observation(string File,long Bytes,string PrefixHex,string PrefixSha256,string CurrentInventoryCheck,string HeaderCandidate,bool AllSampledBytesZero,Declaration[] Declarations,string? Error);
    static readonly JsonSerializerOptions JsonOptions=new(){PropertyNameCaseInsensitive=true,WriteIndented=true};
    static readonly string[] DefaultKeys=["StartupMovies","SkippableMovies","AlwaysLoadedMovies","Language","PortugueseLanguageExt"];
    public static int Run(string configPath){
        var c=JsonSerializer.Deserialize<Settings>(File.ReadAllText(configPath),JsonOptions)??throw new InvalidDataException("Empty prefix-review settings");
        if(File.Exists(c.Output))throw new IOException("Output already exists");
        var declarations=new List<Declaration>();var configurationErrors=new List<object>();
        foreach(var relative in c.ConfigFiles){
            try{var file=Contained(c.Root,relative);var hash=HashFile(file);declarations.AddRange(ReadDeclarations(File.ReadAllLines(file),relative,hash,c.DeclarationKeys??DefaultKeys));}
            catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException){configurationErrors.Add(new{file=relative,error=e.Message});}
        }
        var observations=new List<Observation>();
        foreach(var line in File.ReadLines(c.Inventory).Where(x=>!string.IsNullOrWhiteSpace(x))){
            var row=JsonSerializer.Deserialize<Row>(line,JsonOptions)??throw new InvalidDataException("Empty inventory row");
            if(!row.Expected||row.Version is not null)continue;
            var associated=declarations.Where(d=>d.Key.EndsWith("Movies",StringComparison.OrdinalIgnoreCase)&&Path.GetFileNameWithoutExtension(row.File).Equals(d.Value,StringComparison.OrdinalIgnoreCase)).ToArray();
            try{
                using var stream=File.OpenRead(Contained(c.Root,row.File));var bytes=new byte[(int)Math.Min(128,stream.Length)];stream.ReadExactly(bytes);
                if(row.PrefixBytes<0||row.PrefixBytes>bytes.Length)throw new InvalidDataException("Invalid inventory prefix length");
                var integrity=stream.Length==row.Bytes&&Hash(bytes.AsSpan(0,row.PrefixBytes))==row.PrefixSha256?"size-and-prefix-unchanged":"changed";
                observations.Add(new(row.File,stream.Length,Convert.ToHexString(bytes),Hash(bytes),integrity,Classify(bytes,stream.Length),bytes.Length>0&&bytes.All(b=>b==0),associated,null));
            }catch(Exception e)when(e is IOException or InvalidDataException or ArgumentException){observations.Add(new(row.File,row.Bytes,"","","failed","not-read",false,associated,e.Message));}
        }
        var groups=observations.GroupBy(x=>x.HeaderCandidate).Select(g=>new{candidate=g.Key,count=g.Count()}).ToArray();
        var report=new{schema=1,inventory=Path.GetFullPath(c.Inventory),inventorySha256=HashFile(c.Inventory),root=Path.GetFullPath(c.Root),
            bytesExaminedPerFileMaximum=128,configurationErrors,declarations,groups,observations,
            limits="Direct offset-zero headers only, no transformations, decryption, payload reading, playback or decoding. Candidates do not prove content validity. Raw bulk has no universal signature; unknown does not rule it out. All-zero sample is not proof of a placeholder. Configuration declarations are not runtime dependency/order/language selection evidence; INI inheritance and operators are preserved, not evaluated."};
        using(var output=new FileStream(c.Output,FileMode.CreateNew))JsonSerializer.Serialize(output,report,JsonOptions);
        Console.WriteLine($"unknownReviewed={observations.Count} empty={observations.Count(x=>x.Bytes==0)} shortUnder16={observations.Count(x=>x.Bytes<16)} zeroPrefix={observations.Count(x=>x.AllSampledBytesZero)} integrityFailures={observations.Count(x=>x.CurrentInventoryCheck!="size-and-prefix-unchanged")} configErrors={configurationErrors.Count} declaredMovieMatches={observations.Count(x=>x.Declarations.Length>0)}");
        foreach(var g in groups)Console.WriteLine($"header={g.candidate} count={g.count}");
        if(observations.Count>0)Console.WriteLine($"minimumBytes={observations.Min(x=>x.Bytes)} maximumBytes={observations.Max(x=>x.Bytes)} distinctFirstEightBytes={observations.Select(x=>x.PrefixHex[..Math.Min(16,x.PrefixHex.Length)]).Distinct().Count()}");
        foreach(var group in observations.GroupBy(x=>x.PrefixHex[..Math.Min(16,x.PrefixHex.Length)]))Console.WriteLine($"prefix8={group.Key} files={group.Count()}");
        foreach(var observation in observations.Where(x=>x.Declarations.Length>0))Console.WriteLine($"movie-name-association={observation.File} declarations={string.Join(',',observation.Declarations.Select(d=>d.Key))}");
        foreach(var d in declarations)Console.WriteLine($"declaration {d.File}:{d.Line} [{d.Section}] {d.Operator}{d.Key}={d.Value}");
        Console.WriteLine($"report={Path.GetFullPath(c.Output)}");
        return observations.Count==0?3:2;
    }
    public static string Classify(ReadOnlySpan<byte> b,long length){
        if(length==0)return "empty-file";
        if(b.Length<4)return "short-prefix-unknown";
        if(b[..4].SequenceEqual(new byte[]{0xc1,0x83,0x2a,0x9e})||b[..4].SequenceEqual(new byte[]{0x9e,0x2a,0x83,0xc1}))return "unreal-magic-only";
        if(b[..4].SequenceEqual("RIFF"u8)&&b.Length>=12){
            var declared=BinaryPrimitives.ReadUInt32LittleEndian(b[4..]);
            if(declared>=4&&(ulong)declared+8==(ulong)length)return "riff-"+Encoding.ASCII.GetString(b.Slice(8,4))+"-header-candidate";
            return "riff-magic-invalid-size";
        }
        if(b[..4].SequenceEqual("OggS"u8)&&b.Length>=27&&b[4]==0)return "ogg-page-header-candidate";
        var tag=Encoding.ASCII.GetString(b[..4]);
        if((tag.StartsWith("BIK",StringComparison.Ordinal)&&"bfghik".Contains(tag[3]))||(tag.StartsWith("KB2",StringComparison.Ordinal)&&"adfghijk".Contains(tag[3]))){
            if(b.Length<36)return "bink-magic-truncated";
            // Header scalars only. No frame table or compressed payload is inspected.
            var frames=BinaryPrimitives.ReadUInt32LittleEndian(b[8..]);
            var width=BinaryPrimitives.ReadUInt32LittleEndian(b[20..]);var height=BinaryPrimitives.ReadUInt32LittleEndian(b[24..]);
            var fpsN=BinaryPrimitives.ReadUInt32LittleEndian(b[28..]);var fpsD=BinaryPrimitives.ReadUInt32LittleEndian(b[32..]);
            var size=BinaryPrimitives.ReadUInt32LittleEndian(b[4..]);
            return frames>0&&width>0&&width<=7680&&height>0&&height<=4800&&fpsN>0&&fpsD>0&&(ulong)size+8==(ulong)length?"bink-header-candidate":"bink-magic-invalid-scalars";
        }
        return "unknown-direct-header";
    }
    static Declaration[] ReadDeclarations(string[] lines,string file,string hash,string[] keys){
        var found=new List<Declaration>();string section="";
        for(int i=0;i<lines.Length;i++){
            var text=lines[i].Trim();if(text.Length==0||text[0] is ';' or '#')continue;
            if(text.StartsWith('[')&&text.EndsWith(']')){section=text[1..^1];continue;}
            var equal=text.IndexOf('=');if(equal<=0)continue;var key=text[..equal].Trim();var op="";
            if(key.Length>0&&"+-.!".Contains(key[0])){op=key[..1];key=key[1..];}
            if(keys.Contains(key,StringComparer.OrdinalIgnoreCase))found.Add(new(file,hash,i+1,section,op,key,text[(equal+1)..].Trim()));
        }return found.ToArray();
    }
    static string Contained(string root,string file){var prefix=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;var full=Path.GetFullPath(Path.Combine(root,file));if(!full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Path escapes root");return full;}
    static string Hash(ReadOnlySpan<byte> bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    static string HashFile(string file){using var s=File.OpenRead(file);return Convert.ToHexStringLower(SHA256.HashData(s));}
    public static int Test(){
        int count=0;void Check(bool ok){if(!ok)throw new InvalidDataException("Prefix test "+count+" failed");count++;}
        Check(Classify([],0)=="empty-file");Check(Classify([1,2],2)=="short-prefix-unknown");Check(Classify(new byte[128],1000)=="unknown-direct-header");
        Check(Classify("MMMMMMMM"u8,1000)=="unknown-direct-header");
        var riff=new byte[12];"RIFF"u8.CopyTo(riff);"WAVE"u8.CopyTo(riff.AsSpan(8));BinaryPrimitives.WriteUInt32LittleEndian(riff.AsSpan(4),4);
        Check(Classify(riff,12)=="riff-WAVE-header-candidate");Check(Classify(riff,13)=="riff-magic-invalid-size");
        var bink=new byte[36];"BIKi"u8.CopyTo(bink);foreach(int offset in new[]{8,20,24,28,32})BinaryPrimitives.WriteUInt32LittleEndian(bink.AsSpan(offset),1);BinaryPrimitives.WriteUInt32LittleEndian(bink.AsSpan(4),28);
        Check(Classify(bink,36)=="bink-header-candidate");bink[32]=0;Check(Classify(bink,36)=="bink-magic-invalid-scalars");Check(Classify("BIKi"u8,4)=="bink-magic-truncated");
        var ogg=new byte[27];"OggS"u8.CopyTo(ogg);Check(Classify(ogg,27)=="ogg-page-header-candidate");ogg[4]=1;Check(Classify(ogg,27)=="unknown-direct-header");
        var declarations=ReadDeclarations(["[FullScreenMovie]","+StartupMovies=First","-StartupMovies=Removed",";Language=Ignored","[Engine.Engine]","Language=INT"],"synthetic.ini","synthetic",DefaultKeys);
        Check(declarations.Length==3);Check(declarations[1].Operator=="-"&&declarations[1].Value=="Removed");Check(declarations[2].Line==6&&declarations[2].Section=="Engine.Engine");
        Console.WriteLine($"{count} synthetic prefix/declaration checks passed");return 0;
    }
}
