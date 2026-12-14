using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using GT7Freecam;
using GT7GarageStudio;

// Actual MEM_FREE/MEM_COMMIT and access-right tests, confined to THIS process.
// The UI is never constructed or shown; its private memory fixture is reused.
// No hook, injected input, real GT7 lookup, connection or process write occurs.
internal static class SessionRecoveryRegression
{
    private const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static readonly List<string> report=new List<string>();
    private static int checks;
    [DllImport("kernel32.dll",SetLastError=true)]private static extern IntPtr VirtualAlloc(IntPtr at,UIntPtr bytes,uint allocation,uint protection);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool VirtualFree(IntPtr at,UIntPtr bytes,uint type);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetProcessTimes(IntPtr process,out long creation,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll")]private static extern bool CloseHandle(IntPtr handle);
    private static int Main()
    {
        try
        {
            TestNormalAndIdempotent();TestFreedSourceRestoresLights();TestCommittedUnreadable(false);TestCommittedUnreadable(true);
            TestFreedSourceWrongIdentity();TestForeignTableKeepsLights();TestFreedComponent();TestEntireOldSceneReleased();
            Log("PASS all "+checks+" session-recovery assertions. Actual memory regions and access-right failures belonged only to this test process.");return 0;
        }
        catch(Exception error){Log("FAIL "+error);return 1;}
        finally{File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"session-recovery-regression-results.txt"),report.ToArray());}
    }
    private static void TestNormalAndIdempotent()
    {
        using(Fixture f=new Fixture())
        {
            f.Lighting.SetHeadlamp(4);f.Lighting.SetExposure(1.5f);
            Check(f.Session.HasPendingRecovery && !f.Session.IsDisposed,"active camera and light edits report pending recovery");
            string warning;Check(f.Session.TryDisconnect(out warning),"normal disconnect restores and disposes the shared session");
            Check(!f.Session.HasPendingRecovery && f.Session.IsDisposed && !f.Camera.Enabled,"successful disconnect clears pending recovery before dropping ownership");
            Check(f.LightsRestored && f.ExposureRestored && f.CameraRestored,"normal disconnect restores exact original camera, lights and exposure");
            int read=f.Lighting.Memory.ReadAttempts,write=f.Lighting.Memory.WriteCount,cameraRead=f.Camera.MemoryReadAttempts,cameraWrite=f.Camera.MemoryWriteAttempts;
            Check(f.Session.TryDisconnect(out warning) && warning==String.Empty,"repeated disconnect is successful and warning-free");
            Check(read==f.Lighting.Memory.ReadAttempts && write==f.Lighting.Memory.WriteCount && cameraRead==f.Camera.MemoryReadAttempts && cameraWrite==f.Camera.MemoryWriteAttempts,"idempotent disconnect performs zero additional reads or writes");
        }
    }
    private static void TestFreedSourceRestoresLights()
    {
        using(Fixture f=new Fixture())
        {
            Region source=f.RelocateSource();f.Lighting.SetHeadlamp(4);f.Lighting.SetExposure(1.5f);
            Check(f.Session.SceneValid() && !f.Camera.SceneBindingReleased,"relocated owned source remains valid before release");
            int writes=f.Camera.MemoryWriteAttempts,lightWrites=f.Lighting.Memory.WriteCount;
            source.Release();
            Check(!f.Session.SceneValid() && !f.Session.OriginalProcessExited,"freed camera allocation differs from process exit");
            string warning;Check(f.Session.TryDisconnect(out warning),"proved freed source permits safe disconnect while car memory is still alive");
            Check(f.Camera.SceneBindingReleased && !f.Camera.Enabled && f.Session.IsDisposed,"source MEM_FREE proof releases installed-camera ownership");
            Check(writes==f.Camera.MemoryWriteAttempts,"released source is never written during restoration");
            Check(f.Lighting.Memory.WriteCount==lightWrites+3 && f.LightsRestored && f.ExposureRestored,"independent exact car ownership still restores headlamp masks and exposure");
            Check(!f.Lighting.HasPendingChanges && !f.Session.HasPendingRecovery,"released camera does not strand independently restorable light records");
        }
    }
    private static void TestCommittedUnreadable(bool cannotQuery)
    {
        using(Fixture f=new Fixture())
        {
            f.RelocateSource();f.Lighting.SetHeadlamp(4);f.Lighting.SetExposure(1.5f);
            int writes=f.Camera.MemoryWriteAttempts;
            // PROCESS_QUERY_INFORMATION permits VirtualQueryEx but not reads;
            // LIMITED_INFORMATION also removes the VirtualQueryEx permission.
            f.RestrictReader(cannotQuery?0x101000U:0x100400U);
            string warning;Check(!f.Session.TryDisconnect(out warning),cannotQuery?"failed source query preserves recovery rather than assuming destruction":"committed source unreadable through this handle preserves recovery");
            Check(f.Camera.Enabled && !f.Camera.SceneBindingReleased && !f.Session.IsDisposed && f.Session.HasPendingRecovery,"uncertain source retains installed-camera ownership and exact session");
            Check(writes==f.Camera.MemoryWriteAttempts && f.SourceStillCloned,"uncertain restoration attempts never write either source interface");
            Check(f.Lighting.HasPendingChanges && !String.IsNullOrEmpty(warning),"uncertain camera preserves light records and reports restoration failure");
            Check(f.ExposureRestored,"independently owned exposure can restore while camera recovery is pending");
            f.RestoreReader();Check(f.Session.TryDisconnect(out warning),"restoring access rights allows retry to finish");
            Check(f.CameraRestored && f.LightsRestored && !f.Session.HasPendingRecovery,"access retry restores originals and clears all pending state");
        }
    }
    private static void TestFreedSourceWrongIdentity()
    {
        using(Fixture f=new Fixture())
        {
            Region source=f.RelocateSource();source.Release();Set(f.Camera,"creationTime",f.Creation+1);
            int writes=f.Camera.MemoryWriteAttempts;string warning;
            Check(!f.Session.TryDisconnect(out warning) && f.Camera.Enabled && !f.Camera.SceneBindingReleased,"MEM_FREE cannot release ownership when original creation time does not match");
            Check(writes==f.Camera.MemoryWriteAttempts && f.Session.HasPendingRecovery,"identity mismatch retains recovery without writing freed memory");
            Set(f.Camera,"creationTime",f.Creation);
            Check(f.Session.TryDisconnect(out warning) && f.Camera.SceneBindingReleased && f.Session.IsDisposed,"matching original process identity permits later safe MEM_FREE recovery");
        }
    }
    private static void TestForeignTableKeepsLights()
    {
        using(Fixture f=new Fixture())
        {
            f.Lighting.SetHeadlamp(4);f.Lighting.SetExposure(1.5f);
            Write64(f.Camera.SourceAddress,0x1454141E8);string warning;
            Check(!f.Session.TryDisconnect(out warning),"foreign camera table is not equivalent to a proved released source");
            Check(!f.Camera.SceneBindingReleased && f.Lighting.HasPendingChanges && !f.Session.IsDisposed,"foreign table keeps light recovery records and session alive");
            Check(Read64(f.Camera.SourceAddress)==0x1454141E8 && !f.Camera.Enabled,"restore leaves foreign primary table untouched while releasing owned secondary");
            Write64(f.Camera.SourceAddress,f.Camera.OriginalVtable);
            Check(f.Session.TryDisconnect(out warning) && f.LightsRestored && f.ExposureRestored,"returning original table allows retry to restore pending lights");
        }
    }
    private static void TestFreedComponent()
    {
        using(Fixture f=new Fixture())
        {
            Region component=f.RelocateComponent();f.Lighting.SetHeadlamp(4);f.Lighting.SetExposure(1.5f);
            int writes=f.Lighting.Memory.WriteCount;component.Release();string warning;
            Check(f.Session.TryDisconnect(out warning),"explicitly released original component lets stale light records be discarded");
            Check(f.Lighting.Memory.WriteCount==writes+1 && f.ExposureRestored,"released component prevents writes to stale car fields while independently restoring exposure");
            Check(f.CameraRestored && !f.Session.HasPendingRecovery && f.Session.IsDisposed,"camera interfaces still restore independently of released scene component");
        }
    }
    private static void TestEntireOldSceneReleased()
    {
        using(Fixture f=new Fixture())
        {
            f.Lighting.SetHeadlamp(4);f.Lighting.SetExposure(1.5f);f.Lighting.SetCameraTimelineHeld(true);
            Check(f.Session.HasPendingRecovery && f.Lighting.HasPendingScope("camera_timeline"),"whole-scene release begins with active camera, lights, exposure and held local track");
            int cameraWrites=f.Camera.MemoryWriteAttempts,writes=f.Lighting.Memory.WriteCount;
            f.ReleaseEntireScene();
            Check(!f.Session.SceneValid() && !f.Session.OriginalProcessExited,"entire old scene is released while original test process remains alive");
            string warning;Check(f.Session.TryDisconnect(out warning),"entire freed scene releases every old ownership record and disconnects successfully");
            Check(f.Camera.SceneBindingReleased && !f.Camera.Enabled && f.Session.IsDisposed && !f.Session.HasPendingRecovery,"whole-scene MEM_FREE proof clears camera and all pending scopes");
            Check(cameraWrites==f.Camera.MemoryWriteAttempts && writes==f.Lighting.Memory.WriteCount,"whole-scene recovery performs zero writes to freed camera, car, state, track or exposure addresses");
            Check(!f.Lighting.HasPendingChanges,"released component and mutation addresses cannot strand light journals");
        }
    }
    private sealed class Region
    {
        internal readonly ulong Address;internal readonly int Bytes;internal bool Released;
        private byte[] backup;
        internal Region(ulong original,int size)
        {
            Bytes=size;IntPtr allocation=VirtualAlloc(IntPtr.Zero,new UIntPtr((uint)size),0x3000,4);
            if(allocation==IntPtr.Zero)throw new InvalidOperationException("self-process region allocation failed");Address=unchecked((ulong)allocation.ToInt64());
            backup=new byte[size];Marshal.Copy(P(original),backup,0,size);Marshal.Copy(backup,0,allocation,size);
        }
        internal Region(ulong original,int size,bool useExisting)
        {if(!useExisting)throw new ArgumentException("expected existing self-process allocation");Address=original;Bytes=size;backup=new byte[size];Marshal.Copy(P(original),backup,0,size);}
        internal void Release(){Marshal.Copy(P(Address),backup,0,Bytes);if(!VirtualFree(P(Address),UIntPtr.Zero,0x8000))throw new InvalidOperationException("self-process release failed");Released=true;}
        internal void RestoreForCleanup(){if(!Released)return;IntPtr restored=VirtualAlloc(P(Address),new UIntPtr((uint)Bytes),0x3000,4);if(restored!=P(Address))throw new InvalidOperationException("self-process cleanup could not restore temporary region");Marshal.Copy(backup,0,restored,Bytes);Released=false;}
        internal void Free(){if(!Released){VirtualFree(P(Address),UIntPtr.Zero,0x8000);Released=true;}}
    }
    private sealed class Fixture:IDisposable
    {
        private readonly object fixture;
        private readonly List<Region> regions=new List<Region>();
        private IntPtr originalReader,restrictedReader;
        internal readonly CameraController Camera;internal readonly GameBackend Lighting;internal readonly StudioSession Session;internal readonly ulong Creation;
        internal Fixture()
        {
            fixture=Activator.CreateInstance(typeof(UiRegression).GetNestedType("Fixture",BindingFlags.NonPublic),Hidden,null,new object[0],null);
            Camera=Get<CameraController>(fixture,"Camera");Lighting=Get<GameBackend>(fixture,"Lighting");Session=Get<StudioSession>(fixture,"Session");
            originalReader=Get<IntPtr>(Camera,"reader");long creation,exit,kernel,user;
            if(!GetProcessTimes(originalReader,out creation,out exit,out kernel,out user))throw new InvalidOperationException("self-process creation time unavailable");
            Creation=unchecked((ulong)creation);Set(Camera,"creationTime",Creation);
        }
        internal Region RelocateSource()
        {
            Region result=new Region(Camera.SourceAddress,0x1000);regions.Add(result);Set(Camera,"source",result.Address);Set(fixture,"source",result.Address);Lighting.Binding.Camera=result.Address;
            ulong impl=Get<ulong>(Camera,"stageImpl");Write64(impl+0x198,result.Address);Write64(Read64(impl+0x30)+0x160,result.Address);
            return result;
        }
        internal Region RelocateComponent()
        {Region result=new Region(Get<ulong>(Camera,"component"),0x100);regions.Add(result);Set(Camera,"component",result.Address);Lighting.Binding.Component=result.Address;return result;}
        internal void ReleaseEntireScene()
        {Region result=new Region(unchecked((ulong)Get<IntPtr>(fixture,"allocation").ToInt64()),0x40000,true);regions.Add(result);Set(fixture,"allocation",IntPtr.Zero);result.Release();}
        internal void RestrictReader(uint rights){restrictedReader=OpenProcess(rights,false,Camera.Pid);if(restrictedReader==IntPtr.Zero)throw new InvalidOperationException("could not open restricted self-process handle");Set(Camera,"reader",restrictedReader);}
        internal void RestoreReader(){if(restrictedReader==IntPtr.Zero)return;Set(Camera,"reader",originalReader);CloseHandle(restrictedReader);restrictedReader=IntPtr.Zero;}
        internal bool SourceStillCloned{get{return Read64(Camera.SourceAddress)==Camera.CloneVtable && Read64(Camera.SourceAddress+0x20)==Camera.CloneSecondaryVtable;}}
        internal bool CameraRestored{get{return Property<bool>("CameraRestored");}}
        internal bool LightsRestored{get{return Property<bool>("LightsRestored");}}
        internal bool ExposureRestored{get{return Property<bool>("ExposureRestored");}}
        private T Property<T>(string name){return (T)fixture.GetType().GetProperty(name,Hidden).GetValue(fixture,null);}
        public void Dispose()
        {
            try
            {
                if(!Session.IsDisposed)
                {
                    RestoreReader();Set(Camera,"creationTime",Creation);foreach(Region region in regions)region.RestoreForCleanup();
                    string warning;Session.TryDisconnect(out warning);
                }
                ((IDisposable)fixture).Dispose();
            }
            finally{foreach(Region region in regions)region.Free();}
        }
    }
    private static IntPtr P(ulong value){return new IntPtr(unchecked((long)value));}
    private static ulong Read64(ulong address){return unchecked((ulong)Marshal.ReadInt64(P(address)));}
    private static void Write64(ulong address,ulong value){Marshal.WriteInt64(P(address),unchecked((long)value));}
    private static T Get<T>(object value,string name){return (T)value.GetType().GetField(name,Hidden).GetValue(value);}
    private static void Set(object value,string name,object data){value.GetType().GetField(name,Hidden).SetValue(value,data);}
    private static void Check(bool passed,string message){checks++;if(!passed)throw new InvalidOperationException(message);Log("PASS "+message);}
    private static void Log(string line){report.Add(line);Console.WriteLine(line);}
}
