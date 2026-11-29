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
        var release=new ReleaseUpdate.Release{tag_name="v0.24",assets=new[]{new ReleaseUpdate.Asset{
            name="DiveLink-Setup-0.24.exe",digest="sha256:"+hash,size=bytes.Length,
            browser_download_url="https://github.com/"+repo+"/releases/download/v0.24/DiveLink-Setup-0.24.exe"}}};
        var json=new JavaScriptSerializer().Serialize(release);
        var update=ReleaseUpdate.Select(json,repo);
        if(update==null || update.VersionText!="0.24")throw new Exception("Missing update");
        update.Verify(bytes);
        bytes[0]^=1;
        try{update.Verify(bytes);throw new Exception("Corrupt installer accepted");}catch(InvalidDataException){}
        foreach(var rejected in new[]{json.Replace("0.24",ReleaseUpdate.Current),json.Replace("0.24","0.23.0"),json.Replace("0.24","0.23"),json.Replace("0.24","0.22"),json.Replace("github.com/","other.invalid/"),json.Replace(hash,"missing"),json.Replace("false","true")})
            if(ReleaseUpdate.Select(rejected,repo)!=null)throw new Exception("Unexpected update");
        Console.WriteLine("PASS upgrade, current version, downgrade, prerelease, canonical asset and digest");
    }
}
