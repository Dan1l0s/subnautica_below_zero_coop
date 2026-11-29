using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

class UpdateCheck {
    static void Main(){
        const string repo="example/DiveLink";
        byte[] bytes=Encoding.ASCII.GetBytes("release fixture");
        string hash;
        using(var sha=SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        var current=new Version(ReleaseUpdate.Current);
        string next=new Version(current.Major,current.Minor+1).ToString();
        var release=new ReleaseUpdate.Release{tag_name="v"+next,assets=new[]{new ReleaseUpdate.Asset{
            name="DiveLink-Setup-"+next+".exe",digest="sha256:"+hash,size=bytes.Length,
            browser_download_url="https://github.com/"+repo+"/releases/download/v"+next+"/DiveLink-Setup-"+next+".exe"}}};
        var json=new JavaScriptSerializer().Serialize(release);
        if(ReleaseUpdate.Read(json.Replace(next,ReleaseUpdate.Current),repo)!=null)throw new Exception("Current release offered");
        try{ReleaseUpdate.Read(json.Replace(hash,"bad"),repo);throw new Exception("Broken manifest reported as current");}catch(InvalidDataException){}
        var update=ReleaseUpdate.Read(json,repo);
        if(update==null || update.VersionText!=next || update.ReleasePage!="https://github.com/"+repo+"/releases/tag/v"+next)throw new Exception("Missing update or release page");
        update.Verify(bytes);
        bytes[0]^=1;
        try{update.Verify(bytes);throw new Exception("Corrupt installer accepted");}catch(InvalidDataException){}
        foreach(var rejected in new[]{json.Replace(next,ReleaseUpdate.Current),json.Replace(next,"0.23.0"),json.Replace(next,"0.23"),json.Replace(next,"0.22"),json.Replace("github.com/","other.invalid/"),json.Replace(hash,"missing"),json.Replace("false","true")})
            if(ReleaseUpdate.Select(rejected,repo)!=null)throw new Exception("Unexpected update");
        Console.WriteLine("PASS upgrade, current version, downgrade, prerelease, canonical asset and digest");
    }
}
