using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using GT7Freecam;
using GT7GarageStudio;
using Microsoft.Win32.SafeHandles;

// Deterministic regression. Every native handle and address refers to this
// executable's synthetic memory. No game search, Connect/Enable or input APIs.
internal static class ShotTimingRegression
{
    private static readonly List<string> Report = new List<string>();
    private static int checks;
    private static int Main()
    {
        try
        {
            Validation(); HoldAndDuration(); CutVariants(); FadeAndTimeout(); AdvanceTimeout();
            PauseAndResume(); RestoreFailure(); SceneChanges(); IndependentControls(); NativeSwitchMonitor();
            Log("PASS all " + checks + " shot-timing assertions. Only self-process memory and a synthetic clock were used.");return 0;
        }
        catch(Exception error){Log("FAIL "+error);return 1;}
        finally{File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"shot-timing-regression-results.txt"),Report.ToArray());}
    }
    private static void Validation()
    {
        using(Fixture f=new Fixture())
        {
            Check(!f.Timing.Enabled && !f.Timing.IsAdvancing && f.Timing.HoldDuration==TimeSpan.FromHours(1),"constructor starts idle with a one-hour duration");
            Check(f.Lighting.Memory.WriteCount==0 && f.Rate==.75F,"session/timing construction is read-only");
            Reject(delegate{f.Timing.Start(TimeSpan.Zero);},"zero duration rejected");Reject(delegate{f.Timing.SetDuration(TimeSpan.FromSeconds(-1));},"negative duration rejected");
            Reject(delegate{f.Timing.SetDuration(TimeSpan.FromMinutes(241));},"duration beyond 240 minutes rejected");
            f.U64(f.Impl+0xC80,4);Reject(delegate{f.Timing.Start(TimeSpan.FromSeconds(5));},"invalid garage path descriptor rejected");f.WritePath("/stage/Menu/Home_Garage_001.evs");
            f.WritePath("/stage/Menu/Home_Racing_001.evs");Reject(delegate{f.Timing.Start(TimeSpan.FromSeconds(5));},"non-garage path rejected");f.WritePath("/stage/Menu/Home_Garage_001.evs");
            f.U64(f.Normal+0x160,f.Source+8);Reject(delegate{f.Timing.Start(TimeSpan.FromSeconds(5));},"mismatched native camera chain rejected");f.U64(f.Normal+0x160,f.Source);
            f.F32(f.Impl+0xD80,Single.NaN);Reject(delegate{f.Timing.Start(TimeSpan.FromSeconds(5));},"invalid motion rate rejected");f.F32(f.Impl+0xD80,.75F);
            Check(f.Lighting.Memory.WriteCount==0 && !f.Timing.Enabled,"all invalid starts leave native memory untouched");
            Check(String.IsNullOrEmpty(f.Timing.Stop()) && f.Lighting.Memory.WriteCount==0,"stopping an idle controller writes nothing");
        }
    }
    private static void HoldAndDuration()
    {
        using(Fixture f=new Fixture())
        {
            f.Timing.Start(TimeSpan.FromSeconds(20));Check(f.Timing.Enabled && f.Timing.IsAdvancing && f.Rate==.75F,"start lets initial native transition run at original speed");
            f.Update(0,false);f.Update(2.99,false);Check(f.Timing.IsAdvancing && f.Rate==.75F,"initial settling does not freeze before three clear seconds");
            f.Update(3,false);Check(!f.Timing.IsAdvancing && f.Held && f.Rate==.75F && f.Timing.Remaining==TimeSpan.FromSeconds(20),"initial clear transition arms full-duration hold");
            f.Update(6,false);Near(f.Timing.Remaining.TotalSeconds,17,"holding counts elapsed seconds");
            int writes=f.Lighting.Memory.WriteCount;f.Timing.SetDuration(TimeSpan.FromSeconds(40));
            Check(f.Lighting.Memory.WriteCount==writes && f.Timing.Remaining==TimeSpan.FromSeconds(40),"changing duration restarts the current hold without writing memory");
            f.Update(45.9,false);Check(!f.Timing.IsAdvancing && f.Held && f.Rate==.75F,"hold remains until the edited duration expires");
            f.Update(46.1,false);Check(f.Timing.IsAdvancing && !f.Held && f.Rate==3 && f.Timing.Remaining==TimeSpan.Zero,"hold expiry releases camera masks and searches for a cut at three-times speed");
            Check(f.YawReleased,"automatic hold expiry releases turntable yaw before advancing the native scene");
            f.SetPose(2.1F,2,3,2.1F,2,2,60);f.Update(46.2,false);Check(f.Timing.IsAdvancing && f.Rate==3,"release-induced native camera motion does not falsely finish cut search");
            f.Fade=.6F;f.Update(46.3,false);Check(f.Timing.IsAdvancing && !f.Held && f.Rate==.75F,"actual native fade returns to original speed to finish transition");
            f.Fade=0;f.Update(46.4,false);f.Update(49.4,false);Check(f.Held && f.Rate==.75F && f.Timing.Remaining==TimeSpan.FromSeconds(40),"new shot rearms the selected camera-track hold duration");
            f.Timing.Start(TimeSpan.FromSeconds(60));Check(f.Timing.Remaining==TimeSpan.FromSeconds(60) && f.Held && f.Rate==.75F,"repeated start changes duration while retaining held shot");
            Check(String.IsNullOrEmpty(f.Timing.Stop()) && !f.Timing.Enabled && !f.Held && f.Rate==.75F,"stop after repeated start restores camera masks and original stage speed");
            Check(f.YawReleased,"stopping shot timing restores native turntable integration without resetting its angle or speed");
            Check(!f.Lighting.HasPendingScope("playback") && !f.Lighting.HasPendingScope("camera_timeline") && f.Timing.StatusText.Length>0,"successful stop clears playback ownership and reports state");
        }
    }
    private static void CutVariants()
    {
        for(int type=0;type<3;type++)using(Fixture f=new Fixture())
        {
            f.StartHold(10);f.Timing.NextShot();Check(f.Rate==3 && !f.Held,"next-shot request releases only camera hold before native cut search "+type);
            Check(f.YawReleased,"manual next-shot releases vehicle yaw before native cut search "+type);
            if(type==0)f.SetPose(2,2,3,2,2,2,60);
            else if(type==1)f.SetPose(1,2,3,1,2,2,77);
            else f.SetPose(1,2,3,2,2,3,60);
            f.Update(3.1,false);Check(f.Rate==3 && f.Timing.IsAdvancing,"position/FOV/direction change alone cannot falsely finish a release-induced cut search "+type);
            if(type==1){Marshal.WriteInt16(Fixture.Pointer(f.Cam+0x68),14);f.Update(3.2,false);}else{f.Fade=.5F;f.Update(3.2,false);}
            Check(f.Rate==.75F && !f.Held && f.Timing.IsAdvancing,"verified fade or camera-sequence change finishes native cut search "+type);
        }
    }
    private static void FadeAndTimeout()
    {
        using(Fixture f=new Fixture())
        {
            f.StartHold(10);f.Fade=.8F;f.Update(4,true);Check(f.Rate==.75F && !f.Held && f.Timing.IsAdvancing,"native fade releases camera-only masks even when freecam asks to pause");
            f.Update(5,true);Check(f.Rate==.75F && !f.Held && !f.Timing.Paused,"visible black transition never pauses the camera track midway");
            f.Fade=0;f.Update(6,true);f.Update(8.99,true);Check(f.Rate==.75F && !f.Held && f.Timing.IsAdvancing,"fade-clear lighting delay waits full three seconds");
            f.Fade=.4F;f.Update(9,true);f.Fade=0;f.Update(10,true);f.Update(12.99,true);Check(f.Rate==.75F && !f.Held,"a repeated fade resets the lighting-settle timer");
            f.Update(13,true);Check(f.Held && f.Rate==.75F && !f.Timing.IsAdvancing && f.Timing.Paused,"only a completed clear transition may enter paused holding");
        }
        using(Fixture f=new Fixture())
        {
            f.Fade=1;f.Timing.Start(TimeSpan.FromSeconds(10));f.Update(0,false);f.Update(11.9,false);Check(f.Rate==.75F && f.Timing.Enabled,"stuck fade keeps native playback running before timeout");
            Reject(delegate{f.Update(12.1,false);},"stuck fade reports timeout after twelve seconds");
            Check(!f.Timing.Enabled && f.Rate==.75F && !f.Lighting.HasPendingScope("playback"),"transition timeout restores original speed without freezing black frame");
        }
    }
    private static void AdvanceTimeout()
    {
        using(Fixture f=new Fixture())
        {
            f.StartHold(5);f.Timing.NextShot();f.Update(20.9,false);Check(f.Rate==3,"cut search remains accelerated until eighteen seconds");
            f.Update(21.1,false);Check(f.Rate==.75F && f.Timing.IsAdvancing,"missing cut after eighteen seconds falls back to normal-speed settling");
            f.Update(21.1,false);f.Update(24.1,false);Check(f.Held && f.Rate==.75F && !f.Timing.IsAdvancing,"no-cut fallback settles and safely rearms a hold");
        }
    }
    private static void PauseAndResume()
    {
        using(Fixture f=new Fixture())
        {
            f.StartHold(10);f.Update(5,false);f.Update(6,true);double remaining=f.Timing.Remaining.TotalSeconds;
            f.Update(100,true);Near(f.Timing.Remaining.TotalSeconds,remaining,"freecam pause preserves hold remaining across arbitrary elapsed time");
            Check(f.Timing.Paused && !f.Timing.IsAdvancing && f.Held && f.Rate==.75F,"paused hold never auto-advances");
            Reject(delegate{f.Timing.NextShot();},"manual next-shot rejects a paused freecam hold");
            f.Update(101,false);Near(f.Timing.Remaining.TotalSeconds,remaining,"leaving freecam pause does not charge the final paused interval");
            f.Update(102,false);Near(f.Timing.Remaining.TotalSeconds,remaining-1,"unpaused hold resumes countdown from its prior remaining value");
        }
        using(Fixture f=new Fixture())
        {
            f.StartHold(5);f.Timing.NextShot();f.Update(4,true);Check(f.Rate==3 && !f.Timing.Paused,"pause request cannot freeze a cut search already in progress");
            f.SetPose(2,2,3,2,2,2,60);f.Update(4.1,true);Check(f.Rate==3 && !f.Held,"pause request and release pose jump cannot freeze the old shot");f.Fade=.5F;f.Update(4.2,true);f.Fade=0;f.Update(4.3,true);f.Update(7.3,true);
            Check(f.Held && f.Rate==.75F && f.Timing.Paused && !f.Timing.IsAdvancing,"pause begins after the pending transition settles completely");
        }
    }
    private static void RestoreFailure()
    {
        using(Fixture f=new Fixture())
        {
            f.StartHold(10);f.FailBackendWrites();string warning=f.Timing.Stop();
            Check(!String.IsNullOrEmpty(warning) && f.Timing.Enabled && f.Lighting.HasPendingScope("camera_timeline"),"restore failure retains playback journal and active retry state");
            Check(f.Timing.IsAdvancing,"unresolved camera restoration keeps the camera activation gate busy");Reject(delegate{f.Timing.Start(TimeSpan.FromSeconds(5));},"pending restoration rejects timer restart");
            int activationWrites=f.Lighting.Memory.WriteCount;bool blocked=false;try{f.Session.EnableFreeCamera(TimeSpan.FromSeconds(5));}catch(InvalidOperationException error){blocked=error.Message.Contains("转场");}
            Check(blocked && !f.Camera.Enabled && f.Lighting.Memory.WriteCount==activationWrites,"shared freecam activation rejects pending camera restoration before touching camera state");
            int writes=f.Lighting.Memory.WriteCount;f.Update(100,false);Check(f.Held && f.Rate==.75F && writes==f.Lighting.Memory.WriteCount,"failed restoration prevents further timer control writes");
            Reject(delegate{f.Timing.NextShot();},"next shot cannot restart control while restoration is pending");
            Check(!String.IsNullOrEmpty(f.Timing.Stop()) && f.Lighting.HasPendingScope("camera_timeline"),"repeated failed stop retains the original speed record");
            f.RestoreBackendWrites();Check(String.IsNullOrEmpty(f.Timing.Stop()) && f.Rate==.75F && !f.Timing.Enabled && f.YawReleased,"retry after write access returns restores original speed and turntable flag");
        }
    }
    private static void SceneChanges()
    {
        using(Fixture f=new Fixture())
        {
            f.U64(f.Component+0x20,f.Car+8);Reject(delegate{f.Timing.Start(TimeSpan.FromSeconds(5));},"start rejects changed vehicle before writing");
            Check(f.Lighting.Memory.WriteCount==0,"invalid-scene start writes nothing");f.U64(f.Component+0x20,f.Car);
            f.StartHold(5);int writes=f.Lighting.Memory.WriteCount;f.U64(f.Stage+8,f.Impl+8);
            Reject(delegate{f.Update(4,false);},"active timing rejects a replaced stage implementation");
            Check(writes==f.Lighting.Memory.WriteCount && !f.Timing.Enabled,"released stage is never written during failure cleanup");f.U64(f.Stage+8,f.Impl);
        }
        using(Fixture f=new Fixture())
        {
            f.StartHold(5);f.U64(f.Component+0x20,f.Car+8);Reject(delegate{f.Update(4,false);},"changed vehicle stops timing updates");
            Check(f.Rate==.75F && !f.Held && !f.Timing.Enabled,"same verified stage releases its own camera masks even if vehicle binding is gone");f.U64(f.Component+0x20,f.Car);
        }
    }
    private static void IndependentControls()
    {
        using(Fixture f=new Fixture())
        {
            f.StartHold(10);f.Lighting.SetExposure(1.2F);f.Lighting.SetBrakeLight(true);f.Lighting.SetReverseLight(true);
            for(int mode=0;mode<=4;mode++)
            {
                f.Lighting.SetHeadlamp(mode);Check(f.Held && f.Rate==.75F && !f.Timing.IsAdvancing && f.Lighting.HeadlampMode==mode,"headlamp mode control leaves stage running and camera track held: "+mode);
            }
            f.SetFreecam(true);f.Update(100,true);Check(f.Camera.Enabled && f.Timing.Paused && f.Held && f.Rate==.75F,"timing pause validates this session's exact freecam tables");
            Check(f.Lighting.BrakeLightOn && f.Lighting.ReverseLightOn && Math.Abs(f.Lighting.Exposure-1.2F)<.0001F,"timer and freecam preserve active exposure and lights");
            Check(String.IsNullOrEmpty(f.Timing.Stop()) && f.Camera.Enabled && f.Lighting.BrakeLightOn && !f.Held && f.Rate==.75F,"stopping timing releases camera timeline and keeps freecam lights and stage rate");
            f.SetFreecam(false);f.Now=101;f.Timing.Start(TimeSpan.FromSeconds(10));f.Update(101,false);f.Update(104,false);f.Lighting.RestoreLights();
            Check(f.Timing.Enabled && f.Held && f.Rate==.75F && !f.Lighting.BrakeLightOn && !f.Lighting.ReverseLightOn && f.Lighting.HeadlampMode==1,"restoring lights leaves timer holding and restores new lights plus original headlamp mode");
            string warning=f.Session.RestoreAll();Check(String.IsNullOrEmpty(warning) && !f.Timing.Enabled && f.Rate==.75F && Math.Abs(f.Lighting.Exposure-.25F)<.0001F,"shared restore-all includes timer camera exposure and lights");
        }
    }
    private static void NativeSwitchMonitor()
    {
        using(Fixture f=new Fixture())
        {
            f.Timing.ObserveNativeSwitch();Check(!f.Timing.Enabled && f.Timing.IsAdvancing && f.Timing.NativeSwitchPending,"shoulder handoff can monitor native transition with timing disabled");
            Check(f.Rate==.75F && f.Lighting.Memory.WriteCount==0,"monitor-only start captures no rate ownership and writes nothing");
            f.Fade=.8F;f.Update(0,true);f.Fade=0;f.Update(1,true);f.Update(3.99,true);
            Check(f.Timing.IsAdvancing && f.Rate==.75F,"monitor-only waits for three clear seconds without freezing native playback");
            f.Update(4,true);Check(!f.Timing.Enabled && !f.Timing.IsAdvancing && !f.Timing.NativeSwitchPending && f.Rate==.75F,"monitor-only completion signals safe handoff without enabling or holding timeline");
            Check(f.Lighting.Memory.WriteCount==0 && !f.Lighting.HasPendingScope("playback"),"monitor-only completion remains read-only");
        }
        using(Fixture f=new Fixture())
        {
            f.Timing.ObserveNativeSwitch();f.Update(0,false);f.Now=2;f.Timing.ObserveNativeSwitch();f.Update(2,false);f.Update(4.99,false);
            Check(f.Timing.IsAdvancing,"another shoulder edge restarts the transition settle period");
            f.Update(5,false);Check(!f.Timing.IsAdvancing && f.Lighting.Memory.WriteCount==0,"repeated shoulder transition completes after its own three seconds");
            f.Timing.ObserveNativeSwitch();Check(String.IsNullOrEmpty(f.Timing.Stop()) && !f.Timing.IsAdvancing && !f.Timing.NativeSwitchPending,"stop cancels monitor-only handoff immediately");
            Check(f.Lighting.Memory.WriteCount==0,"canceling monitor-only handoff writes no native state");
        }
        using(Fixture f=new Fixture())
        {
            f.Fade=1;f.Timing.ObserveNativeSwitch();f.Update(0,false);Reject(delegate{f.Update(12.1,false);},"monitor-only stuck fade reports timeout");
            Check(!f.Timing.Enabled && !f.Timing.IsAdvancing && !f.Timing.NativeSwitchPending && f.Rate==.75F,"failed handoff clears pending completion and cannot request automatic freecam restart");
            f.Update(20,false);Check(f.Lighting.Memory.WriteCount==0,"failed monitor stays idle and never writes rate");
        }
        using(Fixture f=new Fixture())
        {
            f.StartHold(10);f.Timing.ObserveNativeSwitch();Check(f.Timing.Enabled && f.Timing.NativeSwitchPending && !f.Held && f.Rate==.75F,"shoulder selection releases held camera track while preserving native stage rate");
            Check(f.YawReleased,"native shoulder handoff releases the held vehicle turntable before switching cameras");
            f.Update(3,false);f.Update(6,false);Check(!f.Timing.IsAdvancing && !f.Timing.NativeSwitchPending && f.Held && f.Rate==.75F,"active-timing shoulder handoff rearms hold after clear lighting delay");
        }
    }
    private static void Check(bool value,string message){checks++;if(!value)throw new InvalidOperationException(message);Log("PASS "+message);}
    private static void Near(double value,double expected,string message){Check(Math.Abs(value-expected)<.00001,message+" actual="+value+" expected="+expected);}
    private static void Reject(Action action,string message){bool rejected=false;try{action();}catch{rejected=true;}Check(rejected,message);}
    private static void Log(string message){Report.Add(message);Console.WriteLine(message);}
    private static void Set(object value,string field,object data){value.GetType().GetField(field,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public).SetValue(value,data);}
    private sealed class Fixture:IDisposable
    {
        [DllImport("kernel32.dll",SetLastError=true)]private static extern IntPtr VirtualAlloc(IntPtr at,UIntPtr size,uint allocation,uint protection);
        [DllImport("kernel32.dll")]private static extern bool VirtualFree(IntPtr at,UIntPtr size,uint type);
        [DllImport("kernel32.dll",SetLastError=true)]private static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
        private IntPtr allocation,settingsMap;private SafeFileHandle writer,restricted;
        internal readonly ulong Component,Stage,Impl,Source,Car,Normal,ActiveState,Scheduler,Array,Cam,Posture,Yaw;private readonly ulong path,fadeParams,clone,secondary;
        internal readonly CameraController Camera;internal readonly GameBackend Lighting;internal readonly StudioSession Session;internal readonly ShotTimingController Timing;
        internal double Now;
        internal Fixture()
        {
            allocation=VirtualAlloc(IntPtr.Zero,new UIntPtr(0x40000),0x3000,4);if(allocation==IntPtr.Zero)throw new InvalidOperationException("test allocation failed");
            settingsMap=VirtualAlloc(P(0x145910000UL),new UIntPtr(0x10000),0x3000,4);if(settingsMap!=P(0x145910000UL))throw new InvalidOperationException("test settings allocation failed");
            ulong block=unchecked((ulong)allocation.ToInt64()),owner=block+0x100,native=block+0x5000,state=block+0x10000,render=block+0x13000,parameters=block+0x14000,settings=block+0x1A000,remote=block+0x20000;
            Component=block;Stage=block+0x200;Impl=block+0x1000;Source=block+0x4000;Car=block+0x8000;Normal=block+0x24000;path=block+0x26000;
            ulong environment=block+0x28000,fadeRender=block+0x29000;fadeParams=block+0x2B000;clone=remote+0x110;secondary=remote+0x210;
            U64(Component,0x145414A70);U64(Component+8,owner);U64(Component+0x20,Car);U64(owner+0x48,Stage);U64(Stage,0x145419688);U64(Stage+8,Impl);U64(Impl+0x198,Source);
            U64(Source,0x1454141E0);U64(Source+0x20,0x145414290);U64(Source+0x80,0x145414310);U64(Source+0x88,native);SetPose(1,2,3,1,2,2,60);
            U64(Car+0x2228,state);U64(Car+0x60,render);U64(render+0x138,parameters);F32(parameters+0x4DE0,1);U64(0x145916D40,settings);F32(settings+0x10C,.25F);Marshal.WriteInt32(P(state+0x1258),0x4000);Marshal.WriteInt32(P(state+0x1254),0x30);
            ActiveState=block+0x30000;U64(Car+0xA8,ActiveState);Marshal.WriteInt32(P(ActiveState+0x1258),0x4000);
            Scheduler=block+0x32000;Array=block+0x33000;Cam=Array+0x88;Posture=block+0x38000;Yaw=block+0x38200;InitializeCameraScheduler(block);
            U64(Impl+0x30,Normal);U64(Normal,0x145417E58);U64(Normal+0x48,Stage);U64(Normal+0x160,Source);U64(Source+8,Normal);WritePath("/stage/Menu/Home_Garage_001.evs");F32(Impl+0xD80,.75F);
            U64(Impl+0x218,environment);U64(environment,fadeRender);U64(fadeRender+0x16F0,fadeParams);Fade=0;
            int ownPid;using(Process self=Process.GetCurrentProcess())ownPid=self.Id;IntPtr reader=OpenProcess(0x100410,false,ownPid),cameraWriter=OpenProcess(0x100438,false,ownPid);
            if(reader==IntPtr.Zero||cameraWriter==IntPtr.Zero)throw new InvalidOperationException("self-process camera handle failed");
            Camera=(CameraController)FormatterServices.GetUninitializedObject(typeof(CameraController));Set(Camera,"sync",new object());Set(Camera,"reader",reader);Set(Camera,"writer",cameraWriter);Set(Camera,"<Pid>k__BackingField",ownPid);
            Set(Camera,"component",Component);Set(Camera,"owner",owner);Set(Camera,"car",Car);Set(Camera,"stage",Stage);Set(Camera,"stageImpl",Impl);Set(Camera,"source",Source);Set(Camera,"nativeImpl",native);Set(Camera,"remoteBase",remote);Set(Camera,"cloneVtable",clone);Set(Camera,"cloneSecondaryVtable",secondary);
            Pose pose=new Pose{Eye=new V3(1,2,3),Target=new V3(1,2,2),Up=new V3(0,1,0),Fov=60};Set(Camera,"pose",pose);Set(Camera,"initialPose",pose);Camera.Speed=.5F;
            byte[] template=new byte[0x100];Marshal.Copy(P(Source),template,0,template.Length);Set(Camera,"cameraTemplate",template);
            ProcessMemory memory=(ProcessMemory)FormatterServices.GetUninitializedObject(typeof(ProcessMemory));writer=new SafeFileHandle(OpenProcess(0x100438,false,ownPid),true);Set(memory,"handle",writer);Set(memory,"Pid",ownPid);Set(memory,"Base",0x140000000UL);
            Bindings binding=new Bindings{Component=Component,Owner=owner,Stage=Stage,Impl=Impl,Camera=Source,Car=Car,State=state,Render=render,Parameters=parameters,Exposure=settings+0x10C};Features features=new Features{exposure=true,headlamps=true,turn_signals=true,rear_fog=true,brake_lights=true,reverse_lights=true};
            Lighting=(GameBackend)Activator.CreateInstance(typeof(GameBackend),BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{memory,binding,features},null);
            Session=(StudioSession)Activator.CreateInstance(typeof(StudioSession),BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{Lighting,Camera},null);
            Timing=new ShotTimingController(Lighting,delegate{return Now;});Set(Session,"ShotTiming",Timing);
        }
        internal float Rate{get{return BitConverter.ToSingle(Read(Impl+0xD80,4),0);}}
        internal bool Held{get{return (Marshal.ReadByte(P(Cam+0x5A))&2)==0 && (Marshal.ReadInt32(P(Impl+0x175C))&0x80000)!=0 && (Marshal.ReadByte(P(Yaw+0x245))&1)==0;}}
        internal bool YawReleased{get{return Marshal.ReadByte(P(Yaw+0x245))==0xA5 && BitConverter.ToSingle(Read(Yaw+0x248,4),0)==12.5F && BitConverter.ToSingle(Read(Yaw+0x250,4),0)==-10;}}
        private void InitializeCameraScheduler(ulong block)
        {
            ulong names=block+0x33800;U64(Impl+0xC38,Scheduler);U64(Scheduler,0x1454DA8C8);U64(Scheduler+0xE0,Array);Marshal.WriteInt32(P(Scheduler+0xE8),3);U64(Scheduler+0x90,block+0x33B00);Marshal.WriteInt32(P(Impl+0x175C),0x100040);
            ulong owner=block+0x100;U64(owner,0x145417AB0);U64(owner+0x80,Posture);U64(Posture,0x145415660);U64(Posture+8,owner);Marshal.WriteByte(P(Posture+0x18),4);U64(Posture+0x28,Yaw);Marshal.WriteByte(P(Yaw+0x245),0xA5);F32(Yaw+0x248,12.5F);F32(Yaw+0x24C,2.5F);F32(Yaw+0x250,-10);F32(Yaw+0x254,.5F);
            string[] first={"SCN","CAM","CAR"},second={"generic","generic","car0"};byte[] flags={0xA3,0x23,0xC3};
            for(int index=0;index<3;index++)
            {
                ulong entry=Array+(ulong)(index*0x88),name1=names+(ulong)(index*0x20),name2=name1+0x10;byte[] a=Encoding.ASCII.GetBytes(first[index]+"\0"),b=Encoding.ASCII.GetBytes(second[index]+"\0");Marshal.Copy(a,0,P(name1),a.Length);Marshal.Copy(b,0,P(name2),b.Length);
                U64(entry,0x1454DCF50);U64(entry+8,Scheduler+0x90);U64(entry+0x10,block+0x33A00+(ulong)(index*0x20));U64(entry+0x48,name1);U64(entry+0x50,name2);Marshal.WriteByte(P(entry+0x5A),flags[index]);Marshal.WriteInt32(P(entry+0x5C),0x456780);Marshal.WriteInt32(P(entry+0x60),0x456770);Marshal.WriteInt32(P(entry+0x64),0x1000);U64(entry+0x38,0xA000000D00003B4CUL);Marshal.WriteInt16(P(entry+0x68),(short)(index==1?13:index));
                if(index==2){ulong handler=block+0x33A40;U64(handler,0x14541AC00);U64(handler+8,Stage);U64(handler+0x10,owner);}
            }
        }
        internal int ActiveHeadlampMode{get{return (Marshal.ReadInt32(P(ActiveState+0x1258))&0x1C000)>>14;}}

        internal float Fade{set{F32(fadeParams+0x1C8,value);}}
        internal void StartHold(double seconds){Timing.Start(TimeSpan.FromSeconds(seconds));Update(Now,false);Update(Now+3,false);if(!Held||Rate!=.75F||Timing.IsAdvancing)throw new InvalidOperationException("fixture failed to settle");}
        internal void Update(double now,bool pause){Now=now;Timing.Update(pause);}
        internal void SetFreecam(bool value){U64(Source,value?clone:0x1454141E0);U64(Source+0x20,value?secondary:0x145414290);Set(Camera,"enabled",value);}
        internal void WritePath(string value){byte[] bytes=Encoding.ASCII.GetBytes(value);Marshal.Copy(bytes,0,P(path),bytes.Length);U64(Impl+0xC70,path);U64(Impl+0xC80,(ulong)bytes.Length);U64(Impl+0xC88,(ulong)bytes.Length);}
        internal void SetPose(float x,float y,float z,float tx,float ty,float tz,float fov){F32(Source+0x28,fov);F32(Source+0x38,x);F32(Source+0x3C,y);F32(Source+0x40,z);F32(Source+0x44,tx);F32(Source+0x48,ty);F32(Source+0x4C,tz);F32(Source+0x50,0);F32(Source+0x54,1);F32(Source+0x58,0);}
        internal void FailBackendWrites(){int ownPid;using(Process self=Process.GetCurrentProcess())ownPid=self.Id;restricted=new SafeFileHandle(OpenProcess(0x100410,false,ownPid),true);Set(Lighting.Memory,"handle",restricted);}
        internal void RestoreBackendWrites(){Set(Lighting.Memory,"handle",writer);if(restricted!=null){restricted.Dispose();restricted=null;}}
        public void Dispose(){try{RestoreBackendWrites();Session.Dispose();}finally{if(settingsMap!=IntPtr.Zero)VirtualFree(settingsMap,UIntPtr.Zero,0x8000);if(allocation!=IntPtr.Zero)VirtualFree(allocation,UIntPtr.Zero,0x8000);}}
        internal void U64(ulong at,ulong value){Marshal.WriteInt64(P(at),unchecked((long)value));}
        internal void F32(ulong at,float value){byte[] bytes=BitConverter.GetBytes(value);Marshal.Copy(bytes,0,P(at),4);}
        internal static IntPtr Pointer(ulong value){return P(value);}
        private static IntPtr P(ulong value){return new IntPtr(unchecked((long)value));}
        private static byte[] Read(ulong at,int length){byte[] bytes=new byte[length];Marshal.Copy(P(at),bytes,0,length);return bytes;}
    }
}
