using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Collections.Generic;

[assembly: AssemblyVersion("3.0.3.0")]
[assembly: AssemblyFileVersion("3.0.3.0")]
[assembly: AssemblyProduct("GT7GarageStudio")]

namespace GT7GarageStudio
{
    // The public key is pinned in the executable. Release files, URLs, local
    // settings and GitHub metadata cannot replace it or select another host.
    internal sealed class StudioUpdate
    {
        internal const string Product="GT7GarageStudio";
        internal const string AppFile=Product+".exe", Manifest=Product+".update";
        internal const string Releases="https://github.com/xpp94nb/GT7GarageStudio/releases";
        private const string Api="https://api.github.com/repos/xpp94nb/GT7GarageStudio/releases";
        private const string Modulus="5LDu0bLqQZOE2dNEWAwkJt67q0axOk865pIl7h34zXHfRvI7eqyuggtB9LGPHcI3xaQ/SNrPcVRON3yig7YwNzD/13ZBXLeGhSHugVAN2iH1TnJHdfnO2mXs7LH2WOKhgMZwKv5u21XoU0QMI0D4yI8FwTj573UMsECBh8xH0+vblwlo5p6iee5z7/SvXg8PzI303InNyNvfRwB0tV9NLIC+r6ZLDAZyAOgAxNTM8bR13UWZggn6A61Ri4+YorycQcNjKDKeVmF3HxRCHzvpbrZDEIKkxT94WnyTpZI8NwtfyvaY2iP6COGqI+RDKG2tdMe3eMOkpslUsC9fJ+T/xVr+2UzujKaih9qpujgfQ6vwu2m/0mJ+DgWmDt9h31IMTLn9sjaOtKBWNZbwvk2v0Wt1qi6xw5kVF8VA91mJRuVcJ5U5p2timzEGsdk/qqWX6MUWE3v26sURzN7cwOLbOgeGweIWNNr1NMK4UbqlhbBHqZLGDLGc8ElOxz8biDJ1";
        internal static readonly Version Current=new Version(typeof(StudioUpdate).Assembly.GetName().Version.ToString(3));
        internal readonly Version Version;
        internal readonly int Length;
        internal readonly string Hash;
        private readonly byte[] signedInfo;
        private StudioUpdate(Version version,int length,string hash,byte[] info)
        { Version=version; Length=length; Hash=hash; signedInfo=(byte[])info.Clone(); }

        internal static StudioUpdate Read(byte[] info)
        {
            using(RSACryptoServiceProvider key=new RSACryptoServiceProvider(3072)) {
                key.PersistKeyInCsp=false;
                key.ImportParameters(new RSAParameters { Modulus=Convert.FromBase64String(Modulus), Exponent=new byte[]{1,0,1} });
                return Parse(info,key);
            }
        }
        internal static StudioUpdate Parse(byte[] info,RSACryptoServiceProvider key)
        {
            if(info==null || info.Length>4096) throw new InvalidDataException("更新清单大小异常。");
            string[] fields=Encoding.ASCII.GetString(info).Split('\n');
            Version v; int n;
            if(fields.Length!=5 || fields[0]!=Product || !System.Version.TryParse(fields[1],out v) || v.Build<0 || v.Revision!=-1 ||
                fields[1]!=v.ToString(3) || !Int32.TryParse(fields[2],NumberStyles.None,CultureInfo.InvariantCulture,out n) ||
                n<65536 || n>16777216 || !Regex.IsMatch(fields[3],@"\A[0-9a-f]{64}\z"))
                throw new InvalidDataException("更新清单无效。");
            byte[] data=Encoding.ASCII.GetBytes(String.Join("\n",fields,0,4));
            if(!key.VerifyData(data,CryptoConfig.MapNameToOID("SHA256"),Convert.FromBase64String(fields[4])))
                throw new InvalidDataException("版本签名不匹配，已停止更新。");
            return new StudioUpdate(v,n,fields[3],info);
        }
        internal static string Digest(byte[] data)
        {
            using(SHA256 sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();
        }
        internal void Verify(byte[] bytes)
        {
            if(bytes==null || bytes.Length!=Length || Digest(bytes)!=Hash)
                throw new InvalidDataException("下载文件不完整或校验失败。");
        }
        internal static bool Trusted(Uri uri)
        {
            if(uri==null || !uri.IsAbsoluteUri || uri.Scheme!=Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length>0) return false;
            switch(uri.Host) {
                case "github.com": case "api.github.com": case "release-assets.githubusercontent.com":
                case "github-releases.githubusercontent.com": case "objects.githubusercontent.com": return true;
                default: return false;
            }
        }
        private static byte[] Request(Uri uri,int limit,string accept,CancellationToken token)
        {
            Stopwatch elapsed=Stopwatch.StartNew();
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            for(int hop=0;hop<5;hop++) {
                token.ThrowIfCancellationRequested();
                if(!Trusted(uri)) throw new InvalidDataException("更新地址不受信任。");
                HttpWebRequest request=(HttpWebRequest)WebRequest.Create(uri);
                request.AllowAutoRedirect=false; request.Accept=accept;
                request.UserAgent=Product+"/"+Current; request.Timeout=10000; request.ReadWriteTimeout=10000;
                request.Headers[HttpRequestHeader.CacheControl]="no-cache";
                using(token.Register(request.Abort))
                using(HttpWebResponse response=(HttpWebResponse)request.GetResponse()) {
                    if((int)response.StatusCode>=300 && (int)response.StatusCode<400) {
                        uri=new Uri(uri,response.Headers["Location"]); continue;
                    }
                    if(response.StatusCode!=HttpStatusCode.OK || response.ContentLength>limit)
                        throw new InvalidDataException("更新响应异常。");
                    using(Stream stream=response.GetResponseStream())
                    using(MemoryStream data=new MemoryStream()) {
                        byte[] buffer=new byte[32768];int count;
                        while((count=stream.Read(buffer,0,buffer.Length))>0) {
                            token.ThrowIfCancellationRequested();
                            if(elapsed.Elapsed.TotalSeconds>45 || data.Length+count>limit) throw new InvalidDataException("下载超时或文件过大。");
                            data.Write(buffer,0,count);
                        }
                        return data.ToArray();
                    }
                }
            }
            throw new InvalidDataException("更新重定向次数过多。");
        }
        private static byte[] Fetch(string version,string name,int limit,CancellationToken token)
        {
            string path=version==null ? "latest/download/" : "download/v"+version+"/";
            try { return Request(new Uri(Releases+"/"+path+name),limit,"application/octet-stream",token); }
            catch(WebException) {
                token.ThrowIfCancellationRequested();
                // Some networks only allow the official GitHub REST endpoint.
                string url=Api+(version==null ? "/latest" : "/tags/v"+version);
                byte[] bytes=Request(new Uri(url),512*1024,"application/vnd.github+json",token);
                var doc=new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(bytes)) as Dictionary<string,object>;
                if(doc!=null && doc.ContainsKey("assets") && doc["assets"] is object[])
                    foreach(object item in (object[])doc["assets"]) {
                        var asset=item as Dictionary<string,object>;
                        long id;
                        if(asset!=null && (string)asset["name"]==name && Int64.TryParse(Convert.ToString(asset["id"]),out id) && id>0)
                            return Request(new Uri(Api+"/assets/"+id),limit,"application/octet-stream",token);
                    }
                throw;
            }
        }
        internal static StudioUpdate Latest(CancellationToken token)
        { return Read(Fetch(null,Manifest,4096,token)); }
        internal byte[] Download(CancellationToken token)
        {
            byte[] bytes=Fetch(Version.ToString(3),AppFile,Length,token); Verify(bytes); return bytes;
        }
        internal static void Install(byte[] info,byte[] bytes,string path,Version current)
        {
            StudioUpdate update=Read(info);
            if(update.Version<=current || !String.Equals(Path.GetFileName(path),AppFile,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("仅可更新标准文件名的车库工具到更高版本。");
            update.Verify(bytes);
            string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            bool created=false;
            try {
                using(FileStream stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    created=true;
                    stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                }
                using(FileStream locked=new FileStream(tmp,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)) {
                    update.Verify(File.ReadAllBytes(tmp));
                    if(FileVersionInfo.GetVersionInfo(tmp).FileVersion!=update.Version.ToString(3)+".0")
                        throw new InvalidDataException("下载程序版本与清单不符。");
                    Swap(path,tmp);
                }
            } finally { if(created && File.Exists(tmp)) File.Delete(tmp); }
        }
        internal static void Swap(string path,string tmp)
        {
            // The current image can be renamed on Windows but not overwritten
            // while loaded. Preserve the previous EXE and roll back a failed move.
            string backup=path+".bak";
            // ReplaceFile requests write access to the running image, which
            // Windows denies. Rotate only by renaming within this directory.
            string previous=null;
            if(File.Exists(backup)) {
                previous=backup+"."+Guid.NewGuid().ToString("N")+".tmp";
                File.Move(backup,previous);
            }
            try {
                File.Move(path,backup);
                try { File.Move(tmp,path); }
                catch { File.Move(backup,path); throw; }
            } catch {
                if(previous!=null && !File.Exists(backup)) File.Move(previous,backup);
                throw;
            }
            if(previous!=null) {
                try { File.Delete(previous); }
                catch(IOException) { }
                catch(UnauthorizedAccessException) { }
            }
        }
        internal void InstallHere(byte[] bytes)
        {
            Install(signedInfo,bytes,typeof(StudioUpdate).Assembly.Location,Current);
        }
    }
}
