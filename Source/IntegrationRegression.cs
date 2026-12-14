using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using GT7Freecam;
using GT7GarageStudio;
using Microsoft.Win32.SafeHandles;

// All handles and memory below belong to THIS test executable. No game search,
// Connect/Enable, input mapping, UI, or foreign process access is used.
internal static class IntegrationRegression
{
    private static int checks;
    private static readonly List<string> report = new List<string>();
    private const ulong ImageBase = 0x140000000UL;
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAlloc(IntPtr at, UIntPtr size, uint allocation, uint protection);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFree(IntPtr at, UIntPtr size, uint type);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    private static int Main()
    {
        try
        {
            TestOwnedCameraAndLights();
            Log("PASS " + checks + " integrated assertions; only self-process memory used.");
            return 0;
        }
        catch(Exception error) { Log("FAIL " + error); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "integration-regression-results.txt"), report.ToArray()); }
    }
    private static void TestOwnedCameraAndLights()
    {
        IntPtr allocation = VirtualAlloc(IntPtr.Zero, new UIntPtr(0x40000), 0x3000, 4);
        Check(allocation != IntPtr.Zero, "allocated synthetic object chain");
        IntPtr settingsMap = VirtualAlloc(Pointer(0x145910000UL), new UIntPtr(0x10000), 0x3000, 4);
        Check(settingsMap == Pointer(0x145910000UL), "reserved synthetic settings pointer page");
        CameraController camera = null; GameBackend lighting = null; StudioSession session = null;
        IntPtr restrictedWriter = IntPtr.Zero;
        try
        {
            ulong block = Address(allocation), component = block, owner = block + 0x100, stage = block + 0x200;
            ulong impl = block + 0x1000, source = block + 0x4000, native = block + 0x5000;
            ulong car = block + 0x8000, state = block + 0x10000, render = block + 0x13000;
            ulong parameters = block + 0x14000, settings = block + 0x1A000, remote = block + 0x20000;
            ulong clone = remote + 0x110, secondary = remote + 0x210;
            U64(component, ImageBase + 0x5414A70); U64(component + 8, owner); U64(component + 0x20, car);
            U64(owner + 0x48, stage); U64(stage, ImageBase + 0x5419688); U64(stage + 8, impl); U64(impl + 0x198, source);
            U64(source, clone); U64(source + 0x20, secondary); U64(source + 0x80, ImageBase + 0x5414310); U64(source + 0x88, native);
            F32(source + 0x28, 60); V3(source + 0x38, 1, 2, 3); V3(source + 0x44, 1, 2, 2); V3(source + 0x50, 0, 1, 0);
            U64(car + 0x2228, state); U64(car + 0x60, render); U64(render + 0x138, parameters); F32(parameters + 0x4DE0, 1);
            U64(ImageBase + 0x5916D40, settings); F32(settings + 0x10C, 0.25F);
            uint originalBits = 0x08004005U;
            U32(state + 0x1258, originalBits); U8(car + 0x6C51, 0x05); U8(car + 0x6C55, 0x82);
            ulong activeState=block+0x30000;uint activeOriginal=0x14008009U;U64(car+0xA8,activeState);U32(activeState+0x1258,activeOriginal);
            InitializeCameraScheduler(impl,block);
            uint originalGear = 0xABCD1236U;
            U32(state + 0x1254, originalGear); U8(car + 0x6C52, 0xA5);
            F32(state + 0x64, 0); F32(state + 0x68, .6875F); U8(car + 0x6C54, 0x5A);
            int ownPid; using(Process self = Process.GetCurrentProcess()) ownPid = self.Id;
            IntPtr reader = OpenProcess(0x100410, false, ownPid), writer = OpenProcess(0x100438, false, ownPid);
            Check(reader != IntPtr.Zero && writer != IntPtr.Zero, "camera handles target own PID");
            camera = (CameraController)FormatterServices.GetUninitializedObject(typeof(CameraController));
            Set(camera,"sync",new object()); Set(camera,"reader",reader); Set(camera,"writer",writer); Set(camera,"<Pid>k__BackingField",ownPid);
            Set(camera,"component",component); Set(camera,"owner",owner); Set(camera,"car",car); Set(camera,"stage",stage); Set(camera,"stageImpl",impl);
            Set(camera,"source",source); Set(camera,"nativeImpl",native); Set(camera,"remoteBase",remote); Set(camera,"cloneVtable",clone); Set(camera,"cloneSecondaryVtable",secondary);
            Pose pose = new Pose { Eye = new GT7Freecam.V3(1,2,3), Target = new GT7Freecam.V3(1,2,2), Up = new GT7Freecam.V3(0,1,0), Fov = 60 };
            Set(camera,"pose",pose); Set(camera,"initialPose",pose); Set(camera,"enabled",true);
            byte[] template = new byte[0x100]; Marshal.Copy(Pointer(source),template,0,template.Length); Set(camera,"cameraTemplate",template);
            Set(camera,"journal",new CameraController.CameraJournal()); Set(camera,"journalPath",Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"synthetic-camera-journal.xml"));
            ProcessMemory memory = (ProcessMemory)FormatterServices.GetUninitializedObject(typeof(ProcessMemory));
            IntPtr lightHandle = OpenProcess(0x100438,false,ownPid); Check(lightHandle!=IntPtr.Zero,"lighting handle targets own PID");
            Set(memory,"handle",new SafeFileHandle(lightHandle,true)); Set(memory,"Pid",ownPid); Set(memory,"Base",ImageBase);
            Bindings binding = new Bindings { Component=component, Owner=owner, Stage=stage, Impl=impl, Camera=source, Car=car, State=state, Render=render, Parameters=parameters, Exposure=settings+0x10C };
            Features features = new Features { exposure=true, headlamps=true, turn_signals=true, rear_fog=true, brake_lights=true, reverse_lights=true };
            lighting = (GameBackend)Activator.CreateInstance(typeof(GameBackend),BindingFlags.NonPublic|BindingFlags.Instance,null,new object[]{memory,binding,features},null);
            Check(!lighting.SceneValid(),"uncoordinated original validator rejects freecam table (original conflict reproduced)");
            Set(camera,"<Pid>k__BackingField",ownPid+1); Reject(delegate{lighting.AttachCameraOwner(camera);},"mismatched target PID rejected at attach"); Set(camera,"<Pid>k__BackingField",ownPid);
            Set(camera,"source",source+8); Reject(delegate{lighting.AttachCameraOwner(camera);},"mismatched camera object rejected at attach"); Set(camera,"source",source);
            lighting.AttachCameraOwner(camera);
            session = (StudioSession)Activator.CreateInstance(typeof(StudioSession),BindingFlags.NonPublic|BindingFlags.Instance,null,new object[]{lighting,camera},null);
            Check(session.SceneValid(),"owned primary/secondary camera tables remain a valid integrated scene");
            Check(memory.WriteCount==0,"session attach and validation perform no writes");
            Check(session.ShotTiming!=null && !session.ShotTiming.Enabled && !session.ShotTiming.IsAdvancing,"shared session includes an idle shot-timing controller");
            session.ShotTiming.SetDuration(TimeSpan.FromMinutes(30));session.ShotTiming.Stop();
            Check(memory.WriteCount==0 && session.ShotTiming.HoldDuration==TimeSpan.FromMinutes(30),"configuring an inactive shot timer does not affect freecam or write game state");
            features.brake_lights=false; features.reverse_lights=false;
            Reject(delegate{lighting.SetBrakeLight(true);},"disabled brake-light feature rejects writes");
            Reject(delegate{lighting.SetReverseLight(true);},"disabled reverse-light feature rejects writes");
            Check(memory.WriteCount==0,"unavailable new-light controls perform zero writes");
            features.brake_lights=true; features.reverse_lights=true;
            TestCameraTimeline(lighting,memory,impl,binding.Stage,block);
            TestExtraLights(lighting,memory,camera,block);
            lighting.SetExposure(1.2F); lighting.SetHeadlamp(4); lighting.SetTurn(3); lighting.SetRearFog(true);
            lighting.SetBrakeLight(true); Check(lighting.BrakeLightOn && !lighting.ReverseLightOn,"brake light enables independently while freecam active");
            lighting.SetReverseLight(true); Check(lighting.BrakeLightOn && lighting.ReverseLightOn,"reverse and brake lights work simultaneously");
            Check((ReadU8(car+0x6C51)&0xC0)==0xC0,"brake and headlamp overrides coexist in their shared byte");
            Check((ReadU32(state+0x1254)&~0xF0U)==(originalGear&~0xF0U),"reverse enable preserves all unrelated gear bits");
            lighting.SetBrakeLight(false); Check(!lighting.BrakeLightOn && lighting.ReverseLightOn,"disabling brake light preserves reverse light");
            Check((ReadU8(car+0x6C51)&0xC0)==0xC0,"brake off retains both forced-control bits without clearing headlamp override");
            lighting.SetBrakeLight(true); lighting.SetReverseLight(false); Check(lighting.BrakeLightOn && !lighting.ReverseLightOn,"disabling reverse light preserves brake light");
            Check((ReadU32(state+0x1254)&0xF0)==0x10 && (ReadU8(car+0x6C52)&0x10)!=0,"reverse off selects neutral state with explicit override retained");
            lighting.SetReverseLight(true);
            Check(ReadF32(state+0x68)==.6875F && ReadU8(car+0x6C54)==0x5A,"new light toggles never alter brake input or its control byte");
            Check(Math.Abs(lighting.Exposure-1.2F)<0.0001F,"exposure adjusts while freecam active");
            Check(lighting.HeadlampMode==4 && lighting.TurnMode==3 && lighting.RearFogOn,"all released light controls work while freecam active");
            Check(camera.Enabled && session.SceneValid(),"lighting edits preserve camera ownership");
            U64(source,clone+8); int writes=memory.WriteCount;
            Check(!session.SceneValid(),"foreign primary camera table rejected");
            Reject(delegate {lighting.SetExposure(-1);},"foreign primary ownership prevents writes");
            Reject(delegate {lighting.SetBrakeLight(false);},"foreign primary ownership prevents brake-light writes");
            Reject(delegate {lighting.SetReverseLight(false);},"foreign primary ownership prevents reverse-light writes");
            Check(memory.WriteCount==writes,"foreign ownership writes no lighting/exposure memory");
            string foreignRestore=lighting.RestoreLights(); Check(!String.IsNullOrEmpty(foreignRestore) && lighting.HasPendingChanges,"recoverable foreign ownership keeps pending light records");
            Check(memory.WriteCount==writes,"invalid ownership restore writes no memory"); U64(source,clone);
            U64(source+0x20,secondary+8); Check(!session.SceneValid(),"foreign secondary camera table rejected"); U64(source+0x20,secondary);
            U64(component+0x20,car+8); Check(!session.SceneValid(),"vehicle switch rejected while camera owned"); U64(component+0x20,car);
            U32(state+0x1258,ReadU32(state+0x1258)^0x100U); U8(car+0x6C51,(byte)(ReadU8(car+0x6C51)^0x10)); U8(car+0x6C55,(byte)(ReadU8(car+0x6C55)^0x08));
            U32(state+0x1254,ReadU32(state+0x1254)^0x01000002U); U8(car+0x6C52,(byte)(ReadU8(car+0x6C52)^0x02));
            string restoreLights=lighting.RestoreLights();
            Check(String.IsNullOrEmpty(restoreLights),"light restore succeeds before camera release");
            Check(!lighting.BrakeLightOn && !lighting.ReverseLightOn,"light restore includes brake and reverse lights after repeated toggles");
            Check(ReadU32(state+0x1258)==(originalBits^0x100U),"light restore preserves concurrent unrelated 32-bit changes");
            Check(ReadU8(car+0x6C51)==0x15 && ReadU8(car+0x6C55)==0x8A,"light restore preserves unrelated override bits");
            Check(ReadU32(state+0x1254)==(originalGear^0x01000002U) && ReadU8(car+0x6C52)==0xA7,"reverse restore recovers original gear nibble and preserves concurrent unrelated bits");
            Check(ReadF32(state+0x64)==0 && ReadF32(state+0x68)==.6875F && ReadU8(car+0x6C54)==0x5A,"brake restore returns only its output scalar while leaving driving input untouched");
            F32(state+0x64,.375F); lighting.SetBrakeLight(false); lighting.SetBrakeLight(true); lighting.SetBrakeLight(false);
            Check(String.IsNullOrEmpty(lighting.RestoreLights()) && ReadF32(state+0x64)==.375F,"repeated brake toggles restore exact nonzero original output"); F32(state+0x64,0);
            Check(camera.Enabled && session.SceneValid(),"restore lights leaves freecam enabled");
            Check(Math.Abs(lighting.Exposure-1.2F)<0.0001F,"restore lights leaves exposure unchanged");
            Check(String.IsNullOrEmpty(lighting.RestoreScope("exposure")) && Math.Abs(lighting.Exposure-0.25F)<0.0001F && camera.Enabled,"independent exposure restore keeps freecam active");
            lighting.SetExposure(1.2F);
            lighting.SetHeadlamp(3); lighting.SetTurn(2); lighting.SetRearFog(true); lighting.SetBrakeLight(true); lighting.SetReverseLight(true);
            restrictedWriter=OpenProcess(0x100410,false,ownPid); Check(restrictedWriter!=IntPtr.Zero,"restricted self-process write-failure handle created");
            Set(camera,"writer",restrictedWriter);
            Reject(delegate {session.Dispose();},"camera restoration failure prevents session disposal");
            Check(camera.Enabled,"failed camera restore preserves enabled state for retry");
            Check(Object.ReferenceEquals(session.Camera,camera) && Object.ReferenceEquals(session.Lighting,lighting),"failed disposal retains both backends");
            Check(!lighting.HasPendingChanges && Math.Abs(lighting.Exposure-0.25F)<0.0001F,"camera failure still permits independent exposure/light restoration");
            Check(!lighting.BrakeLightOn && !lighting.ReverseLightOn,"camera restoration failure still restores brake and reverse lights independently");
            Check(ReadF32(state+0x68)==.6875F && ReadU8(car+0x6C54)==0x5A,"failure cleanup leaves brake input fields untouched");
            Check(!Field<bool>(lighting,"disposed"),"failed camera restore leaves lighting handle alive");
            Set(camera,"writer",writer); CloseHandle(restrictedWriter); restrictedWriter=IntPtr.Zero;
            string restored=session.RestoreAll(); Check(String.IsNullOrEmpty(restored),"full restore retry succeeds");
            Check(!camera.Enabled && ReadU64(source)==ImageBase+0x54141E0 && ReadU64(source+0x20)==ImageBase+0x5414290,"full restore releases both camera tables first");
            Check(session.SceneValid(),"restored original camera tables remain a valid scene");
            Check(Math.Abs(lighting.Exposure-0.25F)<0.0001F,"full restore restores original exposure");
            Check(ReadU32(state+0x1258)==(originalBits^0x100U),"full restore restores lights while preserving unrelated bits");
            Check(!lighting.HasPendingChanges,"successful full restore clears mutation journal");
            Check(!session.ShotTiming.Enabled && !session.ShotTiming.IsAdvancing,"shared full restore leaves shot timing and transition monitoring idle");
            session.Dispose(); Check(Field<bool>(lighting,"disposed") && Field<bool>(camera,"disposed"),"successful disposal releases both backends");
            session=null; lighting=null; camera=null;
            Log("PASS integrated camera ownership, simultaneous exposure/lights, exact foreign-table rejection, independent restores, failure retention and retry.");
        }
        finally
        {
            if(restrictedWriter!=IntPtr.Zero) CloseHandle(restrictedWriter);
            try {if(session!=null)session.Dispose(); else {if(camera!=null)camera.Dispose(); if(lighting!=null)lighting.Dispose();}} catch{}
            if(settingsMap!=IntPtr.Zero)VirtualFree(settingsMap,UIntPtr.Zero,0x8000);
            if(allocation!=IntPtr.Zero)VirtualFree(allocation,UIntPtr.Zero,0x8000);
        }
    }

    private static void TestExtraLights(GameBackend lighting,ProcessMemory memory,CameraController camera,ulong block)
    {
        ulong car=block+0x8000,state=block+0x10000,parameters=block+0x14000,source=block+0x4000,impl=block+0x1000,cam=block+0x33088,yaw=block+0x38200;
        U8(car+0x6C56,0xA1);U32(car+0x7D46,0xFFFFBEEF);Marshal.WriteInt16(Pointer(car+0x7D4A),unchecked((short)0x9ABC));F32(parameters+0x634,3.25F);F32(parameters+0x638,-1);F32(parameters+0x63C,-2.5F);
        uint original=ReadU32(state+0x1258);byte fogOverride=ReadU8(car+0x6C55);int writes=memory.WriteCount;
        lighting.Feature.front_fog=false;lighting.Feature.flash_lights=false;lighting.Feature.special_lights=false;lighting.Feature.ranking_lights=false;
        Reject(delegate{lighting.SetFrontFog(true);},"unavailable front fog refuses writes");Reject(delegate{lighting.SetFlashLight(true);},"unavailable flash light refuses writes");Reject(delegate{lighting.SetSpecialLight(true);},"unavailable special light refuses writes");Reject(delegate{lighting.SetRankingLight(3);},"unavailable ranking override refuses writes");
        Check(memory.WriteCount==writes,"all unavailable extra-light controls write nothing");
        lighting.Feature.front_fog=true;lighting.Feature.flash_lights=true;lighting.Feature.special_lights=true;lighting.Feature.ranking_lights=true;
        Check(!lighting.FrontFogOn && !lighting.FlashLightOn && !lighting.SpecialLightOn && lighting.RankingLightPosition==0 && memory.WriteCount==writes,"extra-light readback is read-only and negative native defaults remain unselected");
        Reject(delegate{lighting.SetRankingLight(-1);},"negative ranking selection rejected");Reject(delegate{lighting.SetRankingLight(100);},"ranking selection above ninety-nine rejected");Check(memory.WriteCount==writes,"invalid ranking inputs perform zero writes");
        lighting.SetFrontFog(true);lighting.SetRearFog(true);
        Check((ReadU32(state+0x1258)&0x600000)==0x600000 && (ReadU8(car+0x6C55)&0x60)==0x60,"front and rear fog source requests coexist with their native override bits");
        Check((ReadU32(state+0x1258)&~0x600000U)==(original&~0x600000U) && (ReadU8(car+0x6C55)&~0x60)==(fogOverride&~0x60),"fog operations preserve unrelated headlamp turn signal and override bits");
        lighting.SetFrontFog(false);Check(!lighting.FrontFogOn && lighting.RearFogOn && (ReadU8(car+0x6C55)&0x60)==0x40,"front-fog native Off clears only its source and override while rear fog stays requested");
        lighting.SetRearFog(false);Check(!lighting.RearFogOn && (ReadU8(car+0x6C55)&0x60)==0,"rear-fog native Off clears its own override");
        lighting.SetFlashLight(true);Check(lighting.FlashLightOn && (ReadU32(state+0x1258)&0x02000000)!=0 && ReadU8(car+0x6C56)==0xA3,"flash request sets exactly the native signal source and override");
        lighting.SetFlashLight(false);Check(!lighting.FlashLightOn && ReadU8(car+0x6C56)==0xA3,"flash native Off retains its forced-control override unlike fog Off");
        byte[] rankNeighbors=memory.Read(car+0x7D46,6);
        foreach(int position in new int[]{1,3,99,0})
        {
            lighting.SetRankingLight(position);ushort expected=position==0?(ushort)0xFFFF:(ushort)(position-1);
            Check(unchecked((ushort)Marshal.ReadInt16(Pointer(car+0x7D48)))==expected && lighting.RankingLightPosition==position,"ranking native conversion and readback: "+position);
            byte[] now=memory.Read(car+0x7D46,6);Check(now[0]==rankNeighbors[0] && now[1]==rankNeighbors[1] && now[4]==rankNeighbors[4] && now[5]==rankNeighbors[5],"ranking writes preserve both neighboring words: "+position);
        }
        byte[] paramsBefore=memory.Read(parameters+0x620,0x40);lighting.SetSpecialLight(true);byte[] paramsExpected=(byte[])paramsBefore.Clone();Buffer.BlockCopy(BitConverter.GetBytes(1F),0,paramsExpected,0x18,4);
        Check(lighting.SpecialLightOn && SameBytes(memory.Read(parameters+0x620,0x40),paramsExpected) && lighting.LightScale==1,"special light changes only its native float without altering neighboring renderer values or intensity scale");
        lighting.SetSpecialLight(false);Check(!lighting.SpecialLightOn && ReadF32(parameters+0x638)==0,"special light Off writes the native zero float");lighting.SetSpecialLight(true);
        U8(car+0x6C56,(byte)(ReadU8(car+0x6C56)^8));Check(String.IsNullOrEmpty(lighting.RestoreLights()) && ReadU32(state+0x1258)==original && ReadU8(car+0x6C55)==fogOverride && ReadU8(car+0x6C56)==0xA9,"extra-light restore returns first native source masks and preserves concurrent unrelated override bits");
        Check(ReadF32(parameters+0x638)==-1 && ReadF32(parameters+0x634)==3.25F && ReadF32(parameters+0x63C)==-2.5F && lighting.LightScale==1,"special light restores original negative native float and leaves renderer neighbors and scale intact");U8(car+0x6C56,0xA1);
        Marshal.WriteInt16(Pointer(car+0x7D48),unchecked((short)0xFFFA));lighting.SetRankingLight(99);lighting.SetRankingLight(1);lighting.SetRankingLight(0);Check(String.IsNullOrEmpty(lighting.RestoreLights()) && unchecked((ushort)Marshal.ReadInt16(Pointer(car+0x7D48)))==0xFFFA,"ranking restoration preserves the exact first two-byte original even if it is a nonstandard negative native value");Marshal.WriteInt16(Pointer(car+0x7D48),-1);
        F32(parameters+0x638,Single.NaN);writes=memory.WriteCount;Reject(delegate{lighting.SetSpecialLight(true);},"nonfinite original special-light value rejects capture");Check(memory.WriteCount==writes && !lighting.HasPendingChanges,"invalid renderer float produces no write or pending mutation");F32(parameters+0x638,-1);
        lighting.SetCameraTimelineHeld(true);byte[] camBefore=memory.Read(cam,0x88),yawBefore=memory.Read(yaw,0x300);uint motion=ReadU32(impl+0x175C);
        lighting.SetFrontFog(true);lighting.SetRearFog(true);lighting.SetFlashLight(true);lighting.SetSpecialLight(true);lighting.SetRankingLight(7);
        Check(camera.Enabled && lighting.SceneValid() && ReadF32(impl+0xD80)==.75F && ReadU32(impl+0x175C)==motion && SameBytes(memory.Read(cam,0x88),camBefore) && SameBytes(memory.Read(yaw,0x300),yawBefore),"all extra-light edits coexist with exact freecam ownership and camera/turntable hold without stopping native stage time");
        ulong originalTable=ReadU64(source);U64(source,originalTable+8);writes=memory.WriteCount;
        Reject(delegate{lighting.SetFrontFog(false);},"foreign camera blocks front fog");Reject(delegate{lighting.SetFlashLight(false);},"foreign camera blocks flash");Reject(delegate{lighting.SetSpecialLight(false);},"foreign camera blocks special light");Reject(delegate{lighting.SetRankingLight(0);},"foreign camera blocks ranking override");
        string foreign=lighting.RestoreLights();Check(memory.WriteCount==writes && !String.IsNullOrEmpty(foreign) && lighting.HasPendingChanges,"invalid camera ownership preserves extra-light restoration records without writing");U64(source,originalTable);
        Check(String.IsNullOrEmpty(lighting.RestoreLights()) && !lighting.FrontFogOn && !lighting.FlashLightOn && ReadF32(parameters+0x638)==-1 && lighting.RankingLightPosition==0,"extra-light restoration retry returns every new native value");
        Check(SameBytes(memory.Read(cam,0x88),camBefore) && SameBytes(memory.Read(yaw,0x300),yawBefore) && ReadF32(impl+0xD80)==.75F,"restoring extra lights preserves camera and turntable hold");lighting.SetCameraTimelineHeld(false);
        SafeFileHandle saved=Field<SafeFileHandle>(memory,"handle");using(SafeFileHandle restricted=new SafeFileHandle(OpenProcess(0x100410,false,memory.Pid),true))
        {
            Set(memory,"handle",restricted);try{Reject(delegate{lighting.SetRankingLight(7);},"failed ranking write reports error");Check(lighting.HasPendingChanges && lighting.RankingLightPosition==0,"failed ranking write retains its two-byte original for safe retry");Check(!String.IsNullOrEmpty(lighting.RestoreLights()) && lighting.HasPendingChanges,"failed extra-light restoration keeps its journal");}finally{Set(memory,"handle",saved);}
        }
        Check(String.IsNullOrEmpty(lighting.RestoreLights()) && !lighting.HasPendingChanges && lighting.RankingLightPosition==0,"write-access recovery restores and clears pending ranking mutation");
        lighting.SetRankingLight(4);lighting.SetSpecialLight(true);writes=memory.WriteCount;
        using(SafeFileHandle unreadable=new SafeFileHandle(OpenProcess(0x100000,false,memory.Pid),true))
        {
            Set(memory,"handle",unreadable);try{Reject(delegate{lighting.SetFlashLight(true);},"read failure rejects a new light write");Check(!String.IsNullOrEmpty(lighting.RestoreLights()) && lighting.HasPendingChanges && memory.WriteCount==writes,"read failure preserves original ranking and special-light records without writing stale addresses");}finally{Set(memory,"handle",saved);}
        }
        Check(String.IsNullOrEmpty(lighting.RestoreLights()) && lighting.RankingLightPosition==0 && ReadF32(parameters+0x638)==-1 && !lighting.HasPendingChanges,"read-access recovery retries exact new-light restoration");
    }
    private static void InitializeCameraScheduler(ulong impl,ulong block)
    {
        ulong scheduler=block+0x32000,array=block+0x33000,names=block+0x33800;U64(impl+0xC38,scheduler);U64(scheduler,ImageBase+0x54DA8C8);U64(scheduler+0xE0,array);U32(scheduler+0xE8,3);U32(scheduler+0xEC,0x12345678);U64(scheduler+0x90,block+0x33B00);U32(block+0x33B00,0x46535645);U32(impl+0x175C,0x100040);F32(impl+0xD80,.75F);
        ulong owner=block+0x100,posture=block+0x38000,yaw=block+0x38200;U64(owner,ImageBase+0x5417AB0);U64(owner+0x80,posture);U64(posture,ImageBase+0x5415660);U64(posture+8,owner);U8(posture+0x18,4);U64(posture+0x28,yaw);U8(yaw+0x245,0xA5);F32(yaw+0x248,12.5F);F32(yaw+0x24C,2.5F);F32(yaw+0x250,-10);F32(yaw+0x254,.5F);
        string[] first={"SCN","CAM","CAR"},second={"generic","generic","car0"};byte[] flags={0xA3,0x23,0xC3};
        for(int index=0;index<3;index++)
        {
            ulong entry=array+(ulong)(index*0x88),name1=names+(ulong)(index*0x20),name2=name1+0x10;byte[] a=System.Text.Encoding.ASCII.GetBytes(first[index]+"\0"),b=System.Text.Encoding.ASCII.GetBytes(second[index]+"\0");Marshal.Copy(a,0,Pointer(name1),a.Length);Marshal.Copy(b,0,Pointer(name2),b.Length);
            U64(entry,ImageBase+0x54DCF50);U64(entry+8,scheduler+0x90);U64(entry+0x10,block+0x33A00+(ulong)(index*0x20));U64(entry+0x48,name1);U64(entry+0x50,name2);U8(entry+0x5A,flags[index]);U32(entry+0x5C,0x456780);U32(entry+0x60,0x456770);U32(entry+0x64,0x1000);U64(entry+0x38,0xA000000D00003B4CUL);Marshal.WriteInt16(Pointer(entry+0x68),(short)(index==1?13:index));
            if(index==2){ulong handler=ReadU64(entry+0x10);U64(handler,ImageBase+0x541AC00);U64(handler+8,block+0x200);U64(handler+0x10,owner);}
        }
    }
    private static void TestCameraTimeline(GameBackend lighting,ProcessMemory memory,ulong impl,ulong stage,ulong block)
    {
        ulong scheduler=block+0x32000,array=block+0x33000,cam=array+0x88,yaw=block+0x38200;uint motion=ReadU32(impl+0x175C);byte[] sceneBefore=memory.Read(array,0x88),carBefore=memory.Read(array+0x110,0x88),camBefore=memory.Read(cam,0x88),yawBefore=memory.Read(yaw,0x300);string identity=lighting.ReadCameraTimelineIdentity();
        lighting.SetCameraTimelineHeld(true);byte[] expected=(byte[])camBefore.Clone();expected[0x5A]=(byte)(expected[0x5A]&~2);
        Check(SameBytes(memory.Read(cam,0x88),expected),"camera hold changes only CAM run bit and leaves its clock PC and sequence untouched");
        Check(SameBytes(memory.Read(array,0x88),sceneBefore) && SameBytes(memory.Read(array+0x110,0x88),carBefore),"camera hold leaves entire non-CAM scene and vehicle entries unchanged");
        Check(ReadF32(impl+0xD80)==.75F && ReadU32(impl+0x175C)==(motion|0x80000U) && ReadU32(scheduler+0xEC)==0x12345678,"camera hold preserves normal stage rate and global clock while disabling native camera movement");
        Check(identity==lighting.ReadCameraTimelineIdentity(),"camera run-bit pause does not alter the scheduler's sequence identity");
        byte[] yawExpected=(byte[])yawBefore.Clone();yawExpected[0x245]&=0xFE;Check(SameBytes(memory.Read(yaw,0x300),yawExpected),"hold pauses only the vehicle yaw integration flag without changing angle velocity matrices or other posture fields");
        lighting.SetHeadlamp(4);lighting.SetBrakeLight(true);lighting.RestoreLights();Check(ReadU8(cam+0x5A)==0x21 && ReadU8(yaw+0x245)==0xA4 && ReadF32(impl+0xD80)==.75F,"light controls and light restoration preserve the held camera track turntable and running stage");
        U8(cam+0x5A,(byte)(ReadU8(cam+0x5A)|0x40));U32(impl+0x175C,ReadU32(impl+0x175C)^0x80U);U8(yaw+0x245,(byte)(ReadU8(yaw+0x245)^0x40));lighting.SetCameraTimelineHeld(false);
        Check(ReadU8(cam+0x5A)==0x63 && ReadU32(impl+0x175C)==(motion^0x80U),"camera release restores only owned mask bits and retains concurrent unrelated changes");
        Check(ReadU8(yaw+0x245)==0xE5 && ReadF32(yaw+0x248)==12.5F && ReadF32(yaw+0x250)==-10,"vehicle release restores its original yaw flag while preserving concurrent posture bits and native angle velocity");U8(yaw+0x245,0xA5);
        Check(!lighting.HasPendingScope("camera_timeline") && SameBytes(memory.Read(cam+0x5C,12),SubBytes(camBefore,0x5C,12)) && ReadU64(cam+0x38)==ReadU64From(camBefore,0x38),"camera release clears its journal without rewinding local time or script PC");U8(cam+0x5A,0x23);U32(impl+0x175C,motion);
        int writes=memory.WriteCount;U32(scheduler+0xE8,0);Reject(delegate{lighting.SetCameraTimelineHeld(true);},"camera hold rejects an invalid scheduler count before writing");Check(memory.WriteCount==writes,"invalid scheduler metadata produces zero partial writes");U32(scheduler+0xE8,3);
        ulong camName=ReadU64(cam+0x48),carName=ReadU64(array+0x110+0x48),carTarget=ReadU64(array+0x110+0x50);U64(cam+0x48,carName);writes=memory.WriteCount;Reject(delegate{lighting.SetCameraTimelineHeld(true);},"camera hold rejects a missing CAM/generic track");Check(memory.WriteCount==writes,"missing camera track does not disable native camera movement");U64(cam+0x48,camName);
        U64(array+0x110+0x48,camName);U64(array+0x110+0x50,ReadU64(cam+0x50));writes=memory.WriteCount;Reject(delegate{lighting.SetCameraTimelineHeld(true);},"camera hold rejects duplicate CAM/generic tracks");Check(memory.WriteCount==writes,"ambiguous camera tracks cause zero partial writes");U64(array+0x110+0x48,carName);U64(array+0x110+0x50,carTarget);
        lighting.SetCameraTimelineHeld(true);Marshal.WriteInt16(Pointer(cam+0x68),14);U8(cam+0x5A,0x61);lighting.SetCameraTimelineHeld(false);Check(ReadU8(cam+0x5A)==0x61 && ReadU32(impl+0x175C)==motion && ReadU8(yaw+0x245)==0xA5,"sequence replacement skips the replaced camera entry while independently restoring camera-motion and vehicle yaw masks");Marshal.WriteInt16(Pointer(cam+0x68),13);U8(cam+0x5A,0x23);
        lighting.SetCameraTimelineHeld(true);ulong replacement=block+0x36000;byte[] copied=memory.Read(array,0x198);Marshal.Copy(copied,0,Pointer(replacement),copied.Length);U8(replacement+0x88+0x5A,0x61);U64(scheduler+0xE0,replacement);lighting.SetCameraTimelineHeld(false);
        Check(ReadU8(cam+0x5A)==0x21 && ReadU8(replacement+0x88+0x5A)==0x61 && !lighting.HasPendingScope("camera_timeline"),"array replacement writes neither detached old CAM flags nor new ownership's flags");U64(scheduler+0xE0,array);U8(cam+0x5A,0x23);
        lighting.SetCameraTimelineHeld(true);U32(scheduler+0xE8,2);U8(cam+0x5A,0x61);lighting.SetCameraTimelineHeld(false);Check(ReadU8(cam+0x5A)==0x61,"scheduler count replacement prevents stale entry restoration");U32(scheduler+0xE8,3);U8(cam+0x5A,0x23);
        byte[] cameraText=System.Text.Encoding.ASCII.GetBytes("CAM\0generic\0");Marshal.Copy(cameraText,0,Pointer(block+0x33F00),cameraText.Length);
        foreach(int offset in new int[]{8,0x10,0x48,0x50})
        {
            ulong saved=ReadU64(cam+(ulong)offset),replacementPointer=offset==0x48?block+0x33F00:offset==0x50?block+0x33F04:saved+8;
            lighting.SetCameraTimelineHeld(true);U64(cam+(ulong)offset,replacementPointer);U8(cam+0x5A,0x61);lighting.SetCameraTimelineHeld(false);Check(ReadU8(cam+0x5A)==0x61,"camera ownership token change skips stale restore field +"+offset.ToString("X"));U64(cam+(ulong)offset,saved);U8(cam+0x5A,0x23);
        }
        lighting.SetCameraTimelineHeld(true);SafeFileHandle savedHandle=Field<SafeFileHandle>(memory,"handle");using(SafeFileHandle readOnly=new SafeFileHandle(OpenProcess(0x100410,false,memory.Pid),true))
        {
            Set(memory,"handle",readOnly);try{Reject(delegate{lighting.SetCameraTimelineHeld(false);},"camera hold release reports failed restoration");Check(lighting.HasPendingScope("camera_timeline") && ReadU8(cam+0x5A)==0x21,"failed camera restoration retains its original mask journal for retry");}finally{Set(memory,"handle",savedHandle);}
        }
        lighting.SetCameraTimelineHeld(false);Check(ReadU8(cam+0x5A)==0x23 && ReadU32(impl+0x175C)==motion && ReadU8(yaw+0x245)==0xA5 && !lighting.HasPendingScope("camera_timeline"),"camera hold release retry restores camera and vehicle masks successfully");
        Check(SameBytes(memory.Read(array,0x88),sceneBefore) && SameBytes(memory.Read(array+0x110,0x88),carBefore) && ReadF32(impl+0xD80)==.75F,"camera timeline regression never changes non-CAM state or normal stage speed");
        TestCarYawOwnership(lighting,memory,impl,block);
    }
    private static void TestCarYawOwnership(GameBackend lighting,ProcessMemory memory,ulong impl,ulong block)
    {
        ulong owner=block+0x100,posture=block+0x38000,yaw=block+0x38200,cam=block+0x33088,handler=block+0x33A40;int writes;
        foreach(ulong address in new ulong[]{owner,posture,posture+8,posture+0x28,handler,handler+8,handler+0x10})
        {
            ulong original=ReadU64(address);U64(address,address==posture+0x28?0:original+8);writes=memory.WriteCount;Reject(delegate{lighting.SetCameraTimelineHeld(true);},"invalid vehicle yaw owner rejects hold at +"+(address-block).ToString("X"));Check(memory.WriteCount==writes && ReadU8(cam+0x5A)==0x23 && ReadU8(yaw+0x245)==0xA5,"vehicle ownership preflight rejects all partial camera or yaw writes");U64(address,original);
        }
        F32(yaw+0x250,Single.NaN);writes=memory.WriteCount;Reject(delegate{lighting.SetCameraTimelineHeld(true);},"nonfinite native yaw velocity rejects hold");Check(memory.WriteCount==writes,"nonfinite yaw preflight writes no camera state");F32(yaw+0x250,-10);
        U64(posture+0x10,posture);writes=memory.WriteCount;Reject(delegate{lighting.SetCameraTimelineHeld(true);},"cyclic posture component chain rejects hold");Check(memory.WriteCount==writes,"cyclic posture preflight produces zero writes");U64(posture+0x10,0);
        lighting.SetCameraTimelineHeld(true);lighting.SetCameraTimelineHeld(true);lighting.SetCameraTimelineHeld(false);Check(ReadU8(yaw+0x245)==0xA5,"repeated hold preserves the first enabled yaw flag for restoration");
        U8(yaw+0x245,0xA4);lighting.SetCameraTimelineHeld(true);lighting.SetCameraTimelineHeld(false);Check(ReadU8(yaw+0x245)==0xA4,"a natively disabled turntable remains disabled after hold release");U8(yaw+0x245,0xA5);
        ulong replacement=block+0x39200;U8(replacement+0x245,0xF1);F32(replacement+0x248,4);F32(replacement+0x24C,0);F32(replacement+0x250,-10);F32(replacement+0x254,0);
        lighting.SetCameraTimelineHeld(true);U64(posture+0x28,replacement);lighting.SetCameraTimelineHeld(false);Check(ReadU8(yaw+0x245)==0xA4 && ReadU8(replacement+0x245)==0xF1 && ReadU8(cam+0x5A)==0x23 && (ReadU32(impl+0x175C)&0x80000)==0,"posture implementation replacement skips detached yaw and preserves the replacement while independently releasing camera");U64(posture+0x28,yaw);U8(yaw+0x245,0xA5);
        lighting.SetCameraTimelineHeld(true);U64(owner+0x80,0);lighting.SetCameraTimelineHeld(false);Check(ReadU8(yaw+0x245)==0xA4 && !lighting.HasPendingScope("camera_timeline"),"removed posture component discards stale yaw ownership without writing old memory");U64(owner+0x80,posture);U8(yaw+0x245,0xA5);
        // The lowest usable user address may already be mapped on Windows.
        // Use our own PAGE_NOACCESS page for a deterministic read failure.
        IntPtr deniedPage=VirtualAlloc(IntPtr.Zero,new UIntPtr(4096),0x3000,1);
        Check(deniedPage!=IntPtr.Zero,"allocated private unreadable test page");
        try {
            lighting.SetCameraTimelineHeld(true);
            U64(owner+0x80,Address(deniedPage));
            string warning=lighting.RestoreScope("camera_timeline");
            Check(!String.IsNullOrEmpty(warning) && lighting.HasPendingScope("camera_timeline") && ReadU8(yaw+0x245)==0xA4 && ReadU8(cam+0x5A)==0x23,"unreadable posture chain retains only yaw restoration for retry while camera restoration succeeds");
        } finally {
            U64(owner+0x80,posture);
            VirtualFree(deniedPage,UIntPtr.Zero,0x8000);
        }
        lighting.SetCameraTimelineHeld(false);
        Check(ReadU8(yaw+0x245)==0xA5 && !lighting.HasPendingScope("camera_timeline"),"posture read-failure retry restores the first owned yaw mask");
    }
    private static bool SameBytes(byte[] a,byte[] b){if(a.Length!=b.Length)return false;for(int i=0;i<a.Length;i++)if(a[i]!=b[i])return false;return true;}
    private static byte[] SubBytes(byte[] input,int offset,int count){byte[] part=new byte[count];Buffer.BlockCopy(input,offset,part,0,count);return part;}
    private static ulong ReadU64From(byte[] input,int offset){return BitConverter.ToUInt64(input,offset);}
    private static T Field<T>(object value,string name){return (T)value.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public).GetValue(value);}

    private static void Set(object value,string name,object data){value.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public).SetValue(value,data);}
    private static void Reject(Action action,string message){bool rejected=false;try{action();}catch{rejected=true;}Check(rejected,message);}
    private static void Check(bool value,string message){checks++; if(!value)throw new InvalidOperationException(message);Log("PASS "+message);}
    private static void Log(string message){report.Add(message);Console.WriteLine(message);}
    private static IntPtr Pointer(ulong value){return new IntPtr(unchecked((long)value));}
    private static ulong Address(IntPtr value){return unchecked((ulong)value.ToInt64());}
    private static void U64(ulong address,ulong value){Marshal.WriteInt64(Pointer(address),unchecked((long)value));}
    private static void U32(ulong address,uint value){Marshal.WriteInt32(Pointer(address),unchecked((int)value));}
    private static void U8(ulong address,byte value){Marshal.WriteByte(Pointer(address),value);}
    private static void F32(ulong address,float value){byte[] bytes=BitConverter.GetBytes(value);Marshal.Copy(bytes,0,Pointer(address),4);}
    private static void V3(ulong address,float x,float y,float z){F32(address,x);F32(address+4,y);F32(address+8,z);}
    private static ulong ReadU64(ulong address){return unchecked((ulong)Marshal.ReadInt64(Pointer(address)));}
    private static uint ReadU32(ulong address){return unchecked((uint)Marshal.ReadInt32(Pointer(address)));}
    private static byte ReadU8(ulong address){return Marshal.ReadByte(Pointer(address));}
    private static float ReadF32(ulong address){byte[] bytes=new byte[4];Marshal.Copy(Pointer(address),bytes,0,4);return BitConverter.ToSingle(bytes,0);}
}
