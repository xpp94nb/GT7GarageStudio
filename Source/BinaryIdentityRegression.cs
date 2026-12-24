using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using GT7Freecam;

// File/path tests only: no executable launch, process access, game connection,
// recovery memory write or physical input access. Optional first argument is
// a verified GT7.exe to copy ONCE into this test executable's scratch folder.
internal static class BinaryIdentityRegression
{
    private const string ReviewedHash="64b242a33f3b03ce22132ac29952ce83fa25c19c6d6679ec55c940480b46dc99";
    private static readonly List<string> Report=new List<string>();
    private static readonly string Work=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"binary-identity-fixtures");
    private static int checks;
    private static int Main(string[] args)
    {
        Directory.CreateDirectory(Work);
        try
        {
            NormalizePaths();RecoveryIdentity();ExecutableValidation();FileRecoveryIdentity();CameraLayouts();
            if(args.Length==1)VerifyMovedBinary(args[0]);
            else if(args.Length==0)Log("SKIP optional real-binary relocation: provide one existing AMD64 PE32+ GT7.exe path to verify a single copied file.");
            else throw new ArgumentException("Expected zero arguments or one existing GT7.exe path.");
            Log("PASS all "+checks+" binary-identity assertions. No game executable was launched and no game process was opened.");return 0;
        }
        catch(Exception error){Log("FAIL "+error);return 1;}
        finally{File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"binary-identity-regression-results.txt"),Report.ToArray());}
    }
    private static void CameraLayouts()
    {
        const ulong image = 0x140000000;
        foreach (bool second in new bool[] { false, true })
        {
            ulong primary = image + (second ? 0x580F3C0UL : 0x54141E0UL);
            ulong secondary = image + (second ? 0x580F470UL : 0x5414290UL);
            Dictionary<ulong, ulong> sample = new Dictionary<ulong, ulong> {
                { primary - 16, 0 }, { secondary - 16, unchecked((ulong)-32L) },
                { primary + 0x68, image + (second ? 0x1E9F390UL : 0x20B0080UL) },
                { secondary + 0x10, image + (second ? 0x24D2530UL : 0x27782E0UL) },
                { secondary + 0x18, image + (second ? 0x1E9F5F0UL : 0x20B02E0UL) }
            };
            Func<ulong, ulong> read = delegate(ulong at) {
                ulong value;
                if (!sample.TryGetValue(at, out value)) throw new IOException();
                return value;
            };
            GarageLayout profile = GarageLayout.Detect(image, read);
            Check(profile.Is20 == second && profile.SameTables(image, primary, secondary), "select complete camera profile, 2.0=" + second);
            Check(!new GarageLayout(!second).SameTables(image, primary, secondary), "reject cross-version recovery tables");
            Check(profile.WidgetId(profile.SceneFace) == 0x512B468 && profile.WidgetId(profile.RootWindow) == 0x53509B0,
                "scene and root widgets use the matched camera layout");
            if (second) Check(profile.WidgetId(0x512B468) == 0 && profile.VisibilityFlags == 0x240, "2.0 rejects legacy scene widget and uses new visibility field");
            foreach (ulong at in new List<ulong>(sample.Keys))
            {
                sample[at] ^= 8;
                Reject(delegate { GarageLayout.Detect(image, read); }, "reject incomplete or mixed camera profile");
                sample[at] ^= 8;
            }
        }
    }
    private static void NormalizePaths()
    {
        string[] valid={@"F:\GT7\TuberGT71.2.2\GT7.exe",@"H:\Games\GT7\GT7.exe",@"E:\游戏 工具\GT7 安装目录\GT7.exe",@"H:\Other Drive\中文\gt7.EXE",@"E:/游戏 空格/安装位置/GT7.exe"};
        foreach(string path in valid)
            Check(String.Equals(CameraController.NormalizeGamePath(path),Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase),"absolute GT7 path accepts arbitrary drive and directory: "+path);
        string dotted=CameraController.NormalizeGamePath(@"h:\Games\Temporary\..\GT7 中文\.\gt7.EXE");
        Check(String.Equals(dotted,@"H:\Games\GT7 中文\GT7.exe",StringComparison.OrdinalIgnoreCase),"normalization resolves dot segments and preserves case-insensitive executable identity");
        string[] invalid={null,""," ","GT7.exe",@".\GT7.exe",@"..\GT7.exe",@"F:GT7.exe",@"\Games\GT7.exe",@"H:\Games\Other.exe",@"H:\Games\GT7.dll",@"H:\Games\GT7.exe.bak",@"H:\Games\GT7.exe\"};
        foreach(string path in invalid)
            Reject(delegate{CameraController.NormalizeGamePath(path);},"relative or incorrect executable path rejected: "+(path??"<null>"));
    }
    private static void RecoveryIdentity()
    {
        const ulong created=0x0123456789ABCDEFUL;
        CameraController.CameraJournal record=new CameraController.CameraJournal{Schema=2,Kind="GT7GarageCamera",Sha256=ReviewedHash,Path=@"H:\游戏 库\GT7\GT7.exe",CreationTime=created};
        CameraController.ValidateRecoveryIdentity(record,@"H:\游戏 库\GT7\GT7.exe",created,ReviewedHash);Check(true,"legacy schema2 recovery accepts its matching real hash, creation time and installation path");
        CameraController.ValidateRecoveryIdentity(record,@"h:\游戏 库\GT7\gt7.EXE",created,ReviewedHash);Check(true,"recovery path comparison is case-insensitive");
        CameraController.ValidateRecoveryIdentity(record,@"H:\游戏 库\temporary\..\GT7\.\GT7.exe",created,ReviewedHash);Check(true,"recovery compares normalized dot-segment paths");
        Reject(delegate{CameraController.ValidateRecoveryIdentity(record,@"E:\游戏 库\GT7\GT7.exe",created,ReviewedHash);},"recovery rejects another drive even when hash and creation time match");
        Reject(delegate{CameraController.ValidateRecoveryIdentity(record,@"H:\其他 安装\GT7\GT7.exe",created,ReviewedHash);},"recovery rejects another directory even when hash and creation time match");
        Reject(delegate{CameraController.ValidateRecoveryIdentity(record,record.Path,created+1,ReviewedHash);},"recovery rejects PID-reuse identity with a different process creation time");
        Reject(delegate{CameraController.ValidateRecoveryIdentity(record,@"GT7.exe",created,ReviewedHash);},"recovery rejects a relative actual process path");
        record.Path=@".\GT7.exe";Reject(delegate{CameraController.ValidateRecoveryIdentity(record,@"H:\游戏 库\GT7\GT7.exe",created,ReviewedHash);},"recovery rejects relative recorded installation path");
        Reject(delegate{CameraController.ValidateRecoveryIdentity(null,@"H:\游戏 库\GT7\GT7.exe",created,ReviewedHash);},"recovery rejects a missing identity record");
        record.Path=@"H:\游戏 库\GT7\GT7.exe";
        Reject(delegate{CameraController.ValidateRecoveryIdentity(record,record.Path,created,new string('b',64));},"recovery rejects a different running image hash without imposing a build whitelist");
        foreach(string invalid in new string[]{null,"",new string('a',63),new string('a',65),new string('z',64)})
        {record.Sha256=invalid;Reject(delegate{CameraController.ValidateRecoveryIdentity(record,record.Path,created,ReviewedHash);},"malformed journal hash rejected");}
        record.Sha256=ReviewedHash.ToUpperInvariant();CameraController.ValidateRecoveryIdentity(record,record.Path,created,ReviewedHash);Check(true,"SHA encoding case does not change the actual binary identity");
    }
    private static void ExecutableValidation()
    {
        Check(CameraController.ExpectedSha256==ReviewedHash,"historical public hash remains available without being an admission whitelist");
        string folder=Path.Combine(Work,"错误版本 中文 path");Directory.CreateDirectory(folder);string fake=Path.Combine(folder,"GT7.exe");
        File.WriteAllBytes(fake,new byte[]{0x4D,0x5A,0x47,0x54,0x37,0,1,2,3,4});
        Reject(delegate{CameraController.VerifyBinary(fake);},"a short MZ file is still rejected as an invalid executable");
        File.WriteAllBytes(fake,new byte[0]);Reject(delegate{CameraController.VerifyBinary(fake);},"an empty GT7.exe is rejected");
        string wrongName=Path.Combine(folder,"Other.exe");File.WriteAllBytes(wrongName,new byte[]{0x4D,0x5A});
        Reject(delegate{CameraController.VerifyBinary(wrongName);},"binary verification also rejects wrong executable filenames");
        byte[] pe=Pe(1);File.WriteAllBytes(fake,pe);string first=CameraController.ReadVerifiedSha256(fake);
        Check(first==Sha256(fake)&&first!=ReviewedHash,"a different structurally valid AMD64 PE32+ is admitted without fixed build hash");
        byte[] second=Pe(2);File.WriteAllBytes(fake,second);CameraController.VerifyBinary(fake);
        Check(CameraController.ReadVerifiedSha256(fake)!=first,"a second valid content hash is admitted rather than only one newly allowed hash");
        Action<byte[]>[] corruptions={delegate(byte[] b){b[0]=0;},delegate(byte[] b){Put(b,0x3C,0x7FFFFFFF);},
            delegate(byte[] b){Put(b,0x80,0);},delegate(byte[] b){Short(b,0x84,0x14C);},delegate(byte[] b){Short(b,0x98,0x10B);},
            delegate(byte[] b){Short(b,0x86,0);},delegate(byte[] b){Short(b,0x86,97);},delegate(byte[] b){Short(b,0x94,2);},
            delegate(byte[] b){Put(b,0x98+56,0);},delegate(byte[] b){Put(b,0x98+60,1);},delegate(byte[] b){Put(b,0x98+16,0x2000);},
            delegate(byte[] b){Put(b,0x188+16,0x7FFFFFFF);},delegate(byte[] b){Put(b,0x188+12,0x2000);}};
        foreach(Action<byte[]> corrupt in corruptions){byte[] invalid=(byte[])pe.Clone();corrupt(invalid);File.WriteAllBytes(fake,invalid);Reject(delegate{CameraController.VerifyBinary(fake);},"malformed PE/header/section extent is rejected before native access");}
    }
    private static byte[] Pe(byte marker)
    {
        // An owned structural fixture, never executed or treated as a live
        // camera: native vtables/ABI are still required by the real connector.
        byte[] b=new byte[0x400];Short(b,0,0x5A4D);Put(b,0x3C,0x80);Put(b,0x80,0x4550);Short(b,0x84,0x8664);Short(b,0x86,1);Short(b,0x94,0xF0);Short(b,0x96,0x22);
        Short(b,0x98,0x20B);Put(b,0x98+16,0x1000);Put(b,0x98+32,0x1000);Put(b,0x98+36,0x200);Put(b,0x98+56,0x2000);Put(b,0x98+60,0x200);
        Put(b,0x188+8,0x200);Put(b,0x188+12,0x1000);Put(b,0x188+16,0x200);Put(b,0x188+20,0x200);b[0x200]=0xC3;b[b.Length-1]=marker;return b;
    }
    private static void Put(byte[] data,int at,int value){Buffer.BlockCopy(BitConverter.GetBytes(value),0,data,at,4);}
    private static void Short(byte[] data,int at,ushort value){Buffer.BlockCopy(BitConverter.GetBytes(value),0,data,at,2);}
    private static void FileRecoveryIdentity()
    {
        string directory=Path.Combine(Work,"new hash recovery");Directory.CreateDirectory(directory);string executable=Path.Combine(directory,"GT7.exe");
        File.WriteAllBytes(executable,Pe(5));string actual=CameraController.ReadVerifiedSha256(executable);
        CameraController.CameraJournal record=new CameraController.CameraJournal{Schema=2,Kind="GT7GarageCamera",Path=executable,Sha256=actual,CreationTime=12345};
        CameraController.ValidateRecoveryIdentity(record,executable,12345);Check(true,"recovery verifies an actual newly admitted PE hash from its own file");
        File.WriteAllBytes(executable,Pe(6));CameraController.VerifyBinary(executable);Reject(delegate{CameraController.ValidateRecoveryIdentity(record,executable,12345);},"recovery rejects same-path same-size changed executable even though new content is admissible for a new connection");
        record.Sha256=CameraController.ReadVerifiedSha256(executable);CameraController.ValidateRecoveryIdentity(record,executable,12345);Check(true,"recording the new actual file identity permits that same new file");
        record.Sha256=new string('0',64);Reject(delegate{CameraController.ValidateRecoveryIdentity(record,executable,12345);},"tampering with a well-formed journal hash cannot bypass actual file identity");
    }
    private static void VerifyMovedBinary(string originalPath)
    {
        string source=CameraController.NormalizeGamePath(originalPath);FileInfo info=new FileInfo(source);
        Check(info.Exists,"optional verified source file exists");Log("SOURCE length="+info.Length+" bytes; one copy only.");
        string sourceHash=CameraController.ReadVerifiedSha256(source);Check(sourceHash==Sha256(source),"optional source has valid AMD64 PE32+ shape and its actual hash is recorded");
        if(info.Length>512L*1024*1024){Log("SKIP copying unusually large source (>512 MiB).");return;}
        string destinationFolder=Path.Combine(Work,"迁移电脑 中文 空格","全新安装目录");Directory.CreateDirectory(destinationFolder);
        string destination=Path.Combine(destinationFolder,"GT7.exe");Check(!String.Equals(source,destination,StringComparison.OrdinalIgnoreCase),"relocation target differs from the supplied game installation");
        File.Copy(source,destination,true);
        Check(new FileInfo(destination).Length==info.Length,"single copied game file preserves the exact byte length");
        Check(Sha256(destination)==sourceHash,"copied executable retains its actual SHA-256 in a Chinese directory containing spaces");
        CameraController.VerifyBinary(destination);Check(true,"verified game executable is accepted from its new absolute installation path");
        CameraController.CameraJournal record=new CameraController.CameraJournal{Schema=2,Kind="GT7GarageCamera",Sha256=sourceHash,Path=destination,CreationTime=12345};
        CameraController.ValidateRecoveryIdentity(record,destination,12345);Check(true,"recovery identity accepts that same relocated executable path");
        Reject(delegate{CameraController.ValidateRecoveryIdentity(record,source,12345);},"a relocated recovery record cannot be applied to the original installation path");
        byte originalLastByte;
        using(FileStream copy=File.Open(destination,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            copy.Position=copy.Length-1;originalLastByte=(byte)copy.ReadByte();copy.Position=copy.Length-1;copy.WriteByte((byte)(originalLastByte^0x5A));copy.Flush(true);
        }
        try
        {
            Check(new FileInfo(destination).Length==info.Length && Sha256(destination)!=sourceHash,"one-byte change preserves file size but changes the recorded hash");
            CameraController.VerifyBinary(destination);Check(true,"content changes outside PE structure are not an admission whitelist");
            Reject(delegate{CameraController.ValidateRecoveryIdentity(record,destination,12345);},"same-size changed GT7.exe cannot reuse the old recovery identity");
        }
        finally
        {
            using(FileStream copy=File.Open(destination,FileMode.Open,FileAccess.Write,FileShare.None)){copy.Position=copy.Length-1;copy.WriteByte(originalLastByte);copy.Flush(true);}
        }
        Check(Sha256(destination)==sourceHash,"test restores its own copied executable bytes after recovery rejection");
    }
    private static string Sha256(string path){using(SHA256 sha=SHA256.Create())using(FileStream stream=File.OpenRead(path))return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","").ToLowerInvariant();}
    private static void Reject(Action action,string message){bool rejected=false;try{action();}catch{rejected=true;}Check(rejected,message);}
    private static void Check(bool condition,string message){checks++;if(!condition)throw new InvalidOperationException(message);Log("PASS "+message);}
    private static void Log(string message){Report.Add(message);Console.WriteLine(message);}
}
