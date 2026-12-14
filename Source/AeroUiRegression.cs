using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using GT7Freecam;
using GT7GarageStudio;

// Hidden forms and UiRegression's self-process fixture only. The exit case
// reuses ProcessExitRegression's owned child and forwards its child handshake.
// No GT7 lookup, global hook, input polling, native getter or injection is used.
internal static class AeroUiRegression
{
    private const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static readonly List<string> report=new List<string>();
    private static int checks;
    [DllImport("kernel32.dll",SetLastError=true)]private static extern IntPtr VirtualAlloc(IntPtr address,UIntPtr size,uint allocation,uint protection);
    [DllImport("kernel32.dll")]private static extern bool VirtualFree(IntPtr address,UIntPtr size,uint type);
    [STAThread] private static int Main(string[] args)
    {
        if(args.Length==1 && args[0]=="--exit-test-child")
            return (int)typeof(ProcessExitRegression).GetMethod("Main",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,new object[]{args});
        try
        {
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            TestPollIntegration();TestOfflineAndGuards();TestFirstFrameMatchesVisible();TestToggleAndIndependentLightRestore();TestRestoreEverything();TestDisconnectReconnect();TestSceneDeparture();TestExitedProcess();TestClose();
            Log("PASS all "+checks+" aero UI assertions. Only hidden panels, self-process memory and an owned child were used.");return 0;
        }
        catch(Exception error){Log("FAIL "+error);return 1;}
        finally{File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"aero-ui-regression-results.txt"),report.ToArray());}
    }
    private static void TestFirstFrameMatchesVisible()
    {
        using(Fixture f=new Fixture())using(Panel panel=new Panel())
        {
            float[] visible={-1,.2F,1.25F,-.25F,.5F,.75F,0};f.SetVisible(visible);panel.Mount(f.Session);panel.StartAero(f.Lighting);
            Check(Same(f.Channels(),Floats(visible)),"first UI animation frame exactly preserves all seven currently visible finite values including negative and above-one channels");
            panel.Advance(.05,true);byte[] next=f.Channels();bool continuous=true;
            for(int i=0;i<7;i++){float value=BitConverter.ToSingle(next,i*4);continuous&=Math.Abs(value-visible[i])<.1F && value>=Math.Min(visible[i],1) && value<=Math.Max(visible[i],1);}
            Check(continuous,"first timed UI update moves continuously from visible raw values without normalization or endpoint jump");
        }
    }
    private static void TestPollIntegration()
    {
        MethodInfo poll=typeof(SafeMainForm).GetMethod("PollKeys",Hidden),update=typeof(SafeMainForm).GetMethod("UpdateAeroAnimation",Hidden);
        MethodInfo enabled=typeof(CameraController).GetProperty("Enabled").GetGetMethod();byte[] il=poll.GetMethodBody().GetILAsByteArray();
        int updateAt=LastCall(il,update.MetadataToken),lastEnabled=LastCall(il,enabled.MetadataToken);
        Check(updateAt>=0 && lastEnabled>updateAt,"production PollKeys updates aero before the final freecam-enabled early-return guard");
    }
    private static int LastCall(byte[] il,int token)
    {
        byte[] bytes=BitConverter.GetBytes(token);int found=-1;
        for(int i=0;i+4<il.Length;i++)if((il[i]==0x28||il[i]==0x6F)&&il[i+1]==bytes[0]&&il[i+2]==bytes[1]&&il[i+3]==bytes[2]&&il[i+4]==bytes[3])found=i;
        return found;
    }
    private static void TestOfflineAndGuards()
    {
        using(Panel panel=new Panel())
        {
            Call(panel.Form,"ApplyAeroShortcut");
            Check(Get<AeroController>(panel.Form,"aeroController")==null && Get<StudioSession>(panel.Form,"session")==null,"offline equals action creates no controller or connection");panel.CheckNoHooks();
        }
        using(Fixture f=new Fixture())using(Panel panel=new Panel())
        {
            panel.Mount(f.Session);int writes=f.Lighting.Memory.WriteCount;
            Set(panel.Form,"faulted",true);Call(panel.Form,"ApplyAeroShortcut");Set(panel.Form,"faulted",false);
            Set(panel.Form,"closing",true);Call(panel.Form,"ApplyAeroShortcut");Set(panel.Form,"closing",false);
            using(CancellationTokenSource connecting=new CancellationTokenSource())
            {Set(panel.Form,"connecting",connecting);Call(panel.Form,"ApplyAeroShortcut");Set(panel.Form,"connecting",null);}
            Check(Get<AeroController>(panel.Form,"aeroController")==null && f.Lighting.Memory.WriteCount==writes,"faulted closing or connecting UI neither creates controller nor writes aero");
            f.Lighting.Feature.active_aero=false;Call(panel.Form,"ApplyAeroShortcut");
            Check(f.Lighting.Memory.WriteCount==writes && !f.Lighting.HasPendingScope("aero"),"disabled aero feature performs zero writes through the real UI action");
            Check(f.Camera.Enabled && !Get<bool>(panel.Form,"faulted"),"unavailable aero feature leaves camera and session usable");panel.CheckNoHooks();
        }
    }
    private static void TestToggleAndIndependentLightRestore()
    {
        using(Fixture f=new Fixture())using(Panel panel=new Panel())
        {
            panel.Mount(f.Session);f.Lighting.SetHeadlamp(4);f.Lighting.SetBrakeLight(true);
            byte originalFlag=f.Flag;uint head=f.HeadBits;float brake=f.Brake,fov=f.Camera.Fov;byte[] untouched=f.OtherState();int cameraWrites=f.Camera.MemoryWriteAttempts;
            panel.StartAero(f.Lighting);AeroController controller=Get<AeroController>(panel.Form,"aeroController");
            Check(controller!=null && controller.IsAnimating && controller.HasPendingChanges,"first equals starts a one-shot animation and owns pending aero scope");
            Check(f.AllChannels(0) && f.Flag==(byte)(originalFlag|1),"first equals preserves visible start values while acquiring only its own override bit");
            Check(f.HeadBits==head && f.Brake==brake && Same(untouched,f.OtherState()),"aero action preserves current headlamp brake and unrelated state values");
            Check(f.Camera.Enabled && f.Camera.Fov==fov && f.NativeFov==60 && f.Camera.MemoryWriteAttempts==cameraWrites,"aero action leaves freecam lens source pose and camera publication untouched");
            Check(!Get<Label>(panel.Form,"status").Text.Contains("全展开"),"UI status does not promise a visually verified full deployment");
            panel.Advance(.3,true);float midway=f.FirstChannel;Check(midway>0 && midway<1,"controlled UI frames produce a visible intermediate deployment");
            int pausedWrites=f.Lighting.Memory.WriteCount;byte[] paused=f.Channels();panel.Advance(3,false);
            Check(pausedWrites==f.Lighting.Memory.WriteCount && Same(paused,f.Channels()),"background UI updates pause aero without writing or changing its position");
            panel.Advance(.05,true);Check(pausedWrites==f.Lighting.Memory.WriteCount && Same(paused,f.Channels()),"first foreground tick does not consume elapsed background time or jump forward");
            byte[] beforeReverse=f.Channels();int beforeWrites=f.Lighting.Memory.WriteCount;panel.StartAero(f.Lighting);
            Check(Get<AeroController>(panel.Form,"aeroController")==controller && Same(beforeReverse,f.Channels()) && beforeWrites==f.Lighting.Memory.WriteCount,"second equals reverses current intent without writing or jumping from the last published position");
            panel.Advance(.1,true);Check(f.FirstChannel<midway && f.FirstChannel>=0,"next timed frames move smoothly in the reverse direction");
            panel.Advance(2,true);Check(f.AllChannels(0) && !controller.IsAnimating && !controller.IsDeployed,"reversed animation reaches zero and stops without automatic cycling");
            int settledWrites=f.Lighting.Memory.WriteCount;panel.Advance(3,true);Check(settledWrites==f.Lighting.Memory.WriteCount && f.AllChannels(0),"stopped aero endpoint remains idle until another equals press");
            Check(f.Flag==(byte)(originalFlag|1) && f.Lighting.HasPendingScope("aero"),"endpoint zero retains original snapshot and explicit aero override for later restoration");
            panel.StartAero(f.Lighting);Call(panel.Form,"ToggleShortcutHints");Call(panel.Form,"ToggleCamera");panel.Advance(.3,true);
            Check(!f.Camera.Enabled && !Get<bool>(panel.Form,"shortcutHintsVisible") && f.FirstChannel>0 && f.FirstChannel<1,"native camera mode and hidden shortcut hints do not prevent timed aero animation");
            byte[] beforeLightRestore=f.Channels();
            panel.Click("restoreLights");
            Check(Same(beforeLightRestore,f.Channels()) && controller.IsAnimating && f.Lighting.HasPendingScope("aero") && Get<AeroController>(panel.Form,"aeroController")==controller,"restore-lights button leaves active aero animation position and intent intact");
            Check(f.HeadBits==0x4000 && f.Brake==0 && f.Flag==(byte)(f.OriginalFlag|1),"restore-lights returns headlamp and brake while preserving aero and unrelated override bits");
            Check(!f.Camera.Enabled && f.NativeFov==60,"restoring lights does not enable or move the native camera");
            panel.Advance(2,true);Check(f.AllChannels(1) && !controller.IsAnimating,"animation finishes at one after independent light restoration");
            settledWrites=f.Lighting.Memory.WriteCount;panel.Advance(3,true);Check(settledWrites==f.Lighting.Memory.WriteCount && f.AllChannels(1),"expanded endpoint does not loop or automatically retract");panel.CheckNoHooks();
        }
    }
    private static void TestRestoreEverything()
    {
        using(Fixture f=new Fixture())using(Panel panel=new Panel())
        {
            panel.Mount(f.Session);f.Lighting.SetHeadlamp(4);f.Lighting.SetBrakeLight(true);panel.StartAero(f.Lighting);panel.Advance(.3,true);AeroController old=Get<AeroController>(panel.Form,"aeroController");
            panel.Click("restoreAll");
            Check(f.OriginalChannelsRestored && f.Flag==f.OriginalFlag,"restore-all button restores exact original seven-float bytes and original override bit");
            Check(!f.Lighting.HasPendingScope("aero") && Get<AeroController>(panel.Form,"aeroController")==null,"successful restore-all clears aero journal and resets UI controller");
            Check(!f.Camera.Enabled && f.CameraRestored && !Get<bool>(panel.Form,"faulted") && Get<StudioSession>(panel.Form,"session")==f.Session,"restore-all restores camera and retains a usable linked session");
            int writes=f.Lighting.Memory.WriteCount;panel.Advance(2,true);old.Update(true);
            Check(writes==f.Lighting.Memory.WriteCount && f.OriginalChannelsRestored,"restored UI and stale animation controller cannot resume writes after restore-all");
            panel.StartAero(f.Lighting);panel.Advance(2,true);
            Check(f.AllChannels(1) && Get<AeroController>(panel.Form,"aeroController").IsDeployed,"first equals after restore-all starts from endpoint one again");
            Check(!f.Camera.Enabled && f.NativeFov==60,"aero remains usable with native camera without enabling freecam");
        }
    }
    private static void TestDisconnectReconnect()
    {
        using(Panel panel=new Panel())
        {
            using(Fixture first=new Fixture())
            {
                Set(panel.Form,"aeroController",new AeroController(first.Lighting));panel.Connect(first.Session);
                Check(Get<AeroController>(panel.Form,"aeroController")==null,"successful connector clears any stale aero toggle controller");
                panel.StartAero(first.Lighting);panel.Advance(2,true);panel.StartAero(first.Lighting);panel.Advance(2,true);Check(first.AllChannels(0),"first connection can smoothly reach endpoint zero");
                AeroController old=Get<AeroController>(panel.Form,"aeroController");
                Check((bool)Call(panel.Form,"Disconnect"),"disconnect with pending aero restores successfully");
                Check(first.OriginalChannelsRestored && first.Flag==first.OriginalFlag && first.Session.IsDisposed,"disconnect restores exact aero originals before disposing session");
                Check(Get<StudioSession>(panel.Form,"session")==null && Get<AeroController>(panel.Form,"aeroController")==null,"successful disconnect clears both session and aero intent");
                int writes=first.Lighting.Memory.WriteCount;panel.Advance(2,true);old.Update(true);Check(writes==first.Lighting.Memory.WriteCount && first.OriginalChannelsRestored,"disconnected UI and old controller never restart aero writes");
            }
            using(Fixture next=new Fixture())
            {
                panel.Connect(next.Session);panel.StartAero(next.Lighting);panel.Advance(2,true);
                Check(next.AllChannels(1) && Get<AeroController>(panel.Form,"aeroController").IsDeployed,"reconnection starts a fresh cycle at endpoint one");panel.CheckNoHooks();
                Check((bool)Call(panel.Form,"Disconnect"),"reconnected aero session disconnects normally");
            }
        }
    }
    private static void TestSceneDeparture()
    {
        using(Fixture f=new Fixture())using(Panel panel=new Panel())
        {
            panel.Mount(f.Session);panel.StartAero(f.Lighting);panel.Advance(.3,true);byte[] oldChannels=f.Channels();int writes=f.Lighting.Memory.WriteCount;
            ulong stage=Get<ulong>(f.Camera,"stage"),impl=Get<ulong>(f.Camera,"stageImpl");Marshal.WriteInt64(P(stage+8),unchecked((long)(impl+8)));
            panel.Advance(.05,true);Call(panel.Form,"ApplyAeroShortcut");
            Check(f.Lighting.Memory.WriteCount==writes && Same(oldChannels,f.Channels()),"animation update and equals after explicit scene replacement never write old aero channel addresses");
            Check(f.Session.IsDisposed && Get<StudioSession>(panel.Form,"session")==null && Get<AeroController>(panel.Form,"aeroController")==null,"departure restores or retires old ownership and clears stale aero controller");
            Check(f.CameraRestored && !f.Lighting.HasPendingChanges,"departure independently restores camera and retires old aero scope");
        }
    }
    private static void TestExitedProcess()
    {
        Type type=typeof(ProcessExitRegression).GetNestedType("Fixture",BindingFlags.NonPublic);
        using(IDisposable fixture=(IDisposable)Activator.CreateInstance(type,Hidden,null,new object[0],null))
        using(Panel panel=new Panel())
        {
            StudioSession session=Get<StudioSession>(fixture,"Session");GameBackend backend=Get<GameBackend>(fixture,"Backend");CameraController camera=Get<CameraController>(fixture,"Camera");
            Set(panel.Form,"session",session);Set(panel.Form,"aeroController",new AeroController(backend));Call(fixture,"ExitChild");
            int reads=backend.Memory.ReadAttempts,writes=backend.Memory.WriteAttempts,cameraReads=camera.MemoryReadAttempts,cameraWrites=camera.MemoryWriteAttempts;
            Call(panel.Form,"ApplyAeroShortcut");
            panel.Advance(2,true);
            Check(backend.Memory.ReadAttempts==reads && backend.Memory.WriteAttempts==writes && camera.MemoryReadAttempts==cameraReads && camera.MemoryWriteAttempts==cameraWrites,"equals after original process exit performs zero dead-process memory reads or writes");
            Check(session.IsDisposed && Get<StudioSession>(panel.Form,"session")==null && Get<AeroController>(panel.Form,"aeroController")==null,"exit cleanup retires aero intent with its original process session");panel.CheckNoHooks();
        }
    }
    private static void TestClose()
    {
        using(Fixture f=new Fixture())using(Panel panel=new Panel())
        {
            panel.Mount(f.Session);panel.StartAero(f.Lighting);panel.Advance(.3,true);AeroController old=Get<AeroController>(panel.Form,"aeroController");FormClosingEventArgs closing=new FormClosingEventArgs(CloseReason.UserClosing,false);Call(panel.Form,"OnClosing",panel.Form,closing);
            Check(!closing.Cancel && f.Session.IsDisposed && Get<StudioSession>(panel.Form,"session")==null,"closing the tool completes pending aero recovery before releasing session");
            Check(f.OriginalChannelsRestored && f.Flag==f.OriginalFlag && f.CameraRestored,"closing restores exact aero originals and camera interfaces");
            Check(Get<AeroController>(panel.Form,"aeroController")==null && !f.Lighting.HasPendingChanges,"closing clears aero controller and all journal scopes");
            int writes=f.Lighting.Memory.WriteCount;panel.Advance(2,true);old.Update(true);Check(writes==f.Lighting.Memory.WriteCount && f.OriginalChannelsRestored,"closed UI and old animation controller cannot write restored channels again");
        }
    }
    private sealed class Panel:IDisposable
    {
        internal readonly SafeMainForm Form=new SafeMainForm(false);
        private double now;
        internal Panel(){Get<System.Windows.Forms.Timer>(Form,"timer").Stop();Get<CheckBox>(Form,"pauseDriving").Checked=false;}
        internal void Mount(StudioSession session){Set(Form,"session",session);Call(Form,"RefreshValues");Call(Form,"RefreshEnabled");}
        internal void StartAero(GameBackend backend)
        {if(Get<AeroController>(Form,"aeroController")==null)Set(Form,"aeroController",new AeroController(backend,delegate{return now;}));Call(Form,"ApplyAeroShortcut");}
        internal void Advance(double seconds,bool foreground)
        {int frames=(int)Math.Ceiling(seconds/.05);for(int i=0;i<frames;i++){now+=.05;Call(Form,"UpdateAeroAnimation",foreground);}}
        internal void Connect(StudioSession session)
        {
            Set(Form,"sessionConnector",new Func<int,IProgress<string>,CancellationToken,Task<StudioSession>>(delegate{return Task.FromResult(session);}));
            Check(((Task<bool>)Call(Form,"ConnectToGameAsync",session.Pid,false)).Result,"hidden UI connects only through supplied self-process session seam");
        }
        internal void Click(string field){typeof(Button).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(Get<Button>(Form,field),new object[]{EventArgs.Empty});}
        internal void CheckNoHooks(){Check(!Form.Visible && Get<object>(Form,"hudShortcutHook")==null && Get<object>(Form,"studioShortcuts")==null && Get<object>(Form,"padLease")==null,"aero UI regression installs no keyboard hook input lease or visible panel");}
        public void Dispose(){try{if(Get<StudioSession>(Form,"session")!=null)Call(Form,"Disconnect");}finally{Call(Form,"ReleaseLock");Form.Dispose();}}
    }
    private sealed class Fixture:IDisposable
    {
        private readonly object fixture;private IntPtr statusTables;internal readonly CameraController Camera;internal readonly GameBackend Lighting;internal readonly StudioSession Session;
        internal readonly byte OriginalFlag=0xB4;private readonly byte[] originalChannels;
        internal Fixture()
        {
            fixture=Activator.CreateInstance(typeof(UiRegression).GetNestedType("Fixture",BindingFlags.NonPublic),Hidden,null,new object[0],null);
            Camera=Get<CameraController>(fixture,"Camera");Lighting=Get<GameBackend>(fixture,"Lighting");Session=Get<StudioSession>(fixture,"Session");Lighting.Feature.active_aero=true;
            int[] raw={unchecked((int)0x80000000),0x3E000000,0x3E800000,0x3F000000,0x3F400000,0x3F800000,0x3FA00000};
            for(int i=0;i<7;i++)Marshal.WriteInt32(P(Lighting.Binding.State+0x184UL+(ulong)i*4),raw[i]);Flag=OriginalFlag;
            Marshal.WriteInt32(P(Lighting.Binding.State+0x180),0x11223344);Marshal.WriteInt32(P(Lighting.Binding.State+0x1A0),0x55667788);originalChannels=Channels();
            InitializeVisibleStatus();
        }
        private void InitializeVisibleStatus()
        {
            statusTables=VirtualAlloc(P(0x145440000),new UIntPtr(0x10000),0x3000,4);if(statusTables!=P(0x145440000))throw new InvalidOperationException("self-process aero status table allocation failed");
            Write64(0x14544E548+0x1E0,0x14252B7F0);Write64(0x14544E548+0x1E8,0x14252B820);
            ulong car=Lighting.Binding.Car,staticData=unchecked((ulong)Get<IntPtr>(fixture,"allocation").ToInt64())+0x3A000,active=Get<ulong>(fixture,"activeState"),status=car+0x43A0;
            Write64(car+0xA0,staticData);Write64(car+0xB0,0);Marshal.WriteInt32(P(staticData+0x30),7<<20);Write64(Lighting.Binding.Parameters+0x698,status);
            Write64(status,0x14544E548);Write64(status+0x10,staticData);Write64(status+0x18,0);Write64(status+0x20,active);Write64(status+0x28,active);Marshal.WriteInt32(P(status+0x30),0x3F800000);Marshal.WriteInt32(P(status+0x34),0);
            for(int i=0;i<7;i++)Marshal.WriteInt32(P(active+0x184+(ulong)i*4),0);
        }
        internal byte Flag{get{return Marshal.ReadByte(P(Lighting.Binding.Car+0x6C51));}set{Marshal.WriteByte(P(Lighting.Binding.Car+0x6C51),value);}}
        internal uint HeadBits{get{return unchecked((uint)Marshal.ReadInt32(P(Lighting.Binding.State+0x1258)));}}
        internal float Brake{get{return BitConverter.ToSingle(Read(Lighting.Binding.State+0x64,4),0);}}
        internal float NativeFov{get{return BitConverter.ToSingle(Read(Camera.SourceAddress+0x28,4),0);}}
        internal bool CameraRestored{get{return (bool)fixture.GetType().GetProperty("CameraRestored",Hidden).GetValue(fixture,null);}}
        internal byte[] Channels(){return Read(Lighting.Binding.State+0x184,28);}
        internal bool OriginalChannelsRestored{get{return Same(originalChannels,Channels());}}
        internal bool AllChannels(float value){byte[] bytes=Channels();for(int i=0;i<7;i++)if(BitConverter.ToSingle(bytes,i*4)!=value)return false;return true;}
        internal float FirstChannel{get{return BitConverter.ToSingle(Channels(),0);}}
        internal void SetVisible(float[] values){Marshal.Copy(Floats(values),0,P(Get<ulong>(fixture,"activeState")+0x184),28);}
        internal byte[] OtherState()
        {
            List<byte> bytes=new List<byte>();bytes.AddRange(Read(Lighting.Binding.State+0x180,4));bytes.AddRange(Read(Lighting.Binding.State+0x1A0,4));bytes.AddRange(Read(Lighting.Binding.State+0x68,4));bytes.AddRange(Read(Lighting.Binding.State+0x1254,4));bytes.AddRange(Read(Lighting.Binding.Car+0x6C52,5));bytes.AddRange(Read(Lighting.Binding.Parameters+0x638,4));bytes.AddRange(Read(Lighting.Binding.Car+0x7D48,2));return bytes.ToArray();
        }
        public void Dispose(){try{((IDisposable)fixture).Dispose();}finally{if(statusTables!=IntPtr.Zero)VirtualFree(statusTables,UIntPtr.Zero,0x8000);}}
    }
    private static IntPtr P(ulong value){return new IntPtr(unchecked((long)value));}
    private static void Write64(ulong address,ulong value){Marshal.WriteInt64(P(address),unchecked((long)value));}
    private static byte[] Read(ulong address,int count){byte[] bytes=new byte[count];Marshal.Copy(P(address),bytes,0,count);return bytes;}
    private static bool Same(byte[] a,byte[] b){if(a.Length!=b.Length)return false;for(int i=0;i<a.Length;i++)if(a[i]!=b[i])return false;return true;}
    private static byte[] Floats(float[] values){byte[] bytes=new byte[values.Length*4];Buffer.BlockCopy(values,0,bytes,0,bytes.Length);return bytes;}
    private static T Get<T>(object instance,string name){return (T)instance.GetType().GetField(name,Hidden).GetValue(instance);}
    private static void Set(object instance,string name,object value){instance.GetType().GetField(name,Hidden).SetValue(instance,value);}
    private static object Call(object instance,string method,params object[] args){try{return instance.GetType().GetMethod(method,Hidden|BindingFlags.DeclaredOnly).Invoke(instance,args);}catch(TargetInvocationException error){throw error.InnerException;}}
    private static void Check(bool passed,string line){checks++;if(!passed)throw new InvalidOperationException(line);Log("PASS "+line);}
    private static void Log(string line){report.Add(line);Console.WriteLine(line);}
}
