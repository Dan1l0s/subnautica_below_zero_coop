using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class ReleaseUpdate {
    internal const string Current=ProductVersion.Current;
    internal class Asset {public string name {get;set;} public string digest {get;set;} public long size {get;set;} public string browser_download_url {get;set;} }
    internal class Release {public string tag_name {get;set;} public bool draft {get;set;} public bool prerelease {get;set;} public Asset[] assets {get;set;} }
    internal readonly string VersionText;
    readonly Asset source;
    internal readonly string ReleasePage;
    ReleaseUpdate(string version,Asset asset,string releasePage){VersionText=version;source=asset;ReleasePage=releasePage;}
    internal static string Repository(){
        using(var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("release-repository"))
            return resource==null?"":new StreamReader(resource).ReadToEnd().Trim();
    }
    static readonly HttpClient http=CreateClient();
    static HttpClient CreateClient(){
        System.Net.ServicePointManager.SecurityProtocol|=System.Net.SecurityProtocolType.Tls12;
        var client=new HttpClient{Timeout=TimeSpan.FromSeconds(30),MaxResponseContentBufferSize=64*1024*1024};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DiveLink/"+Current);return client;
    }
    internal static async Task<ReleaseUpdate> Check(string repository){
        if(!Regex.IsMatch(repository,@"\A[A-Za-z0-9-]+/[A-Za-z0-9_.-]+\z"))throw new InvalidDataException("Не задан репозиторий обновлений.");
        string url="https://github.com/"+repository+"/releases/latest/download/update.json?check="+Guid.NewGuid().ToString("N");
        using(var response=await http.GetAsync(url)){
            if(response.StatusCode!=System.Net.HttpStatusCode.NotFound){
                response.EnsureSuccessStatusCode();
                return Read(await response.Content.ReadAsStringAsync(),repository);
            }
        }
        // Older releases were published without a manifest.
        using(var response=await http.GetAsync("https://api.github.com/repos/"+repository+"/releases/latest")){
            if((int)response.StatusCode==403 || (int)response.StatusCode==429)throw new IOException("GitHub ограничил доступ. Повторите позже или откройте релизы.");
            response.EnsureSuccessStatusCode();
            return Read(await response.Content.ReadAsStringAsync(),repository);
        }
    }
    internal static ReleaseUpdate Read(string json,string repository){
        bool current;
        var update=SelectRelease(json,repository,out current);
        if(update==null && !current)throw new InvalidDataException("Не удалось проверить данные релиза.");
        return update;
    }
    internal static ReleaseUpdate Select(string json,string repository){
        bool current;return SelectRelease(json,repository,out current);
    }
    static ReleaseUpdate SelectRelease(string json,string repository,out bool upToDate){
        upToDate=false;
        var release=new JavaScriptSerializer().Deserialize<Release>(json);
        if(release==null || release.draft || release.prerelease || release.tag_name==null || release.assets==null)return null;
        var match=Regex.Match(release.tag_name,@"\Av?(\d+\.\d+(?:\.\d+)?)\z");
        Version version;
        if(!match.Success || !Version.TryParse(match.Groups[1].Value,out version))return null;
        var current=new Version(Current);
        if(new Version(version.Major,version.Minor,Math.Max(version.Build,0))<=new Version(current.Major,current.Minor,Math.Max(current.Build,0))){upToDate=true;return null;}
        string name="DiveLink-Setup-"+version+".exe";
        string url="https://github.com/"+repository+"/releases/download/"+release.tag_name+"/"+name;
        var asset=release.assets.SingleOrDefault(a=>a!=null && a.name==name && a.browser_download_url==url &&
            a.size>0 && a.size<=64*1024*1024 && Regex.IsMatch(a.digest??"",@"\Asha256:[a-fA-F0-9]{64}\z"));
        return asset==null?null:new ReleaseUpdate(version.ToString(),asset,"https://github.com/"+repository+"/releases/tag/"+release.tag_name);
    }
    internal void Verify(byte[] data){
        using(var hash=SHA256.Create()){
            string actual=BitConverter.ToString(hash.ComputeHash(data)).Replace("-","");
            if(data.LongLength!=source.size || !actual.Equals(source.digest.Substring(7),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Размер или контрольная сумма обновления отличается от опубликованной.");
        }
    }
    internal async Task<string> Download(){
        byte[] data=await http.GetByteArrayAsync(source.browser_download_url);
        Verify(data);
        string path=Path.Combine(Path.GetTempPath(),"DiveLink-"+Guid.NewGuid().ToString("N"),source.name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))file.Write(data,0,data.Length);
        return path;
    }
}
