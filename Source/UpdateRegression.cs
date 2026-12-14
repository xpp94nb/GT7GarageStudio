using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using GT7GarageStudio;

internal static class UpdateRegression
{
    private static int count;
    private static void Check(bool ok,string message) {
        if(!ok) throw new InvalidOperationException(message);
        ++count;Console.WriteLine("PASS "+message);
    }
    private static void Reject(Action action,string message) {
        try { action(); } catch(InvalidDataException) {Check(true,message);return;}
        throw new InvalidOperationException(message);
    }
    private static byte[] Signed(RSACryptoServiceProvider key,string v,byte[] payload) {
        string msg="GT7GarageStudio\n"+v+"\n"+payload.Length+"\n"+StudioUpdate.Digest(payload);
        return Encoding.ASCII.GetBytes(msg+"\n"+Convert.ToBase64String(key.SignData(Encoding.ASCII.GetBytes(msg),CryptoConfig.MapNameToOID("SHA256"))));
    }
    public static int Main() {
        try {
            byte[] bytes=new byte[100000];
            using(var key=new RSACryptoServiceProvider(2048)) {
                key.PersistKeyInCsp=false;
                byte[] manifest=Signed(key,"3.10.0",bytes);
                StudioUpdate update=StudioUpdate.Parse(manifest,key);
                Check(update.Version>new Version(3,9,9),"semantic ordering");
                update.Verify(bytes);
                Reject(delegate {StudioUpdate.Read(manifest);},"test signature is not trusted by the production key");
                bytes[12345]=1;
                Reject(delegate {update.Verify(bytes);},"modified payload rejected");
                Reject(delegate {update.Verify(new byte[20]);},"truncated payload rejected");
                manifest[17]=(byte)'9';
                Reject(delegate {StudioUpdate.Parse(manifest,key);},"tampered version rejected");
                foreach(string v in new[]{"3.0","3.0.0.1","3.0.0/other","3.00.1","3.0.0-rc1"})
                    Reject(delegate {StudioUpdate.Parse(Signed(key,v,bytes),key);},"reject noncanonical tag "+v);
            }
            Check(StudioUpdate.Trusted(new Uri(StudioUpdate.Releases)),"HTTPS release origin accepted");
            foreach(string url in new[]{"https://github.com.evil.invalid/path","http://github.com/","https://github.com:444/","https://evil.invalid@github.com/"})
                Check(!StudioUpdate.Trusted(new Uri(url)),"reject untrusted URI "+url);
            string dir=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"update-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string app=Path.Combine(dir,"fixture"),next=app+".new",old=app+".bak";
            File.WriteAllText(app,"one");File.WriteAllText(next,"two");StudioUpdate.Swap(app,next);
            Check(File.ReadAllText(app)=="two" && File.ReadAllText(old)=="one","updated file and previous backup");
            File.WriteAllText(next,"three");StudioUpdate.Swap(app,next);
            Check(File.ReadAllText(app)=="three" && File.ReadAllText(old)=="two","next release rotates the backup");
            bool failed=false;
            try { StudioUpdate.Swap(app,next); } catch(IOException) { failed=true; }
            Check(failed && File.ReadAllText(app)=="three","failed promotion rolls back the current executable");
            Check(File.ReadAllText(old)=="two","failed promotion also preserves the last known backup");
            File.Delete(old);File.Delete(app);Directory.Delete(dir);
            Console.WriteLine("PASS all "+count+" update assertions. Offline data only.");return 0;
        } catch(Exception e) {Console.WriteLine("FAIL "+e);return 1;}
    }
}
