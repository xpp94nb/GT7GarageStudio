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

// The panel is never shown. All connections are supplied as completed tasks
// from UiRegression's self-process allocation. No GT7 discovery, global hook,
// keyboard polling, native input or game process is used.
internal static class ActivationLifecycleRegression
{
    private const BindingFlags Hidden = BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static readonly List<string> report = new List<string>();
    private static int checks;
    private static readonly int OwnPid = Process.GetCurrentProcess().Id;
    [STAThread] private static int Main()
    {
        try
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            TestPidChoice(); TestAutoDiscovery(); TestLateStartAndToggle(); TestFailedConnectRetry(); TestBusyActivation();
            TestDepartureAndReconnect(); TestDepartureRestoreRetry(); TestHintsPreference();
            Log("PASS all "+checks+" F8 activation/lifecycle assertions. Only hidden UI and self-process fixture memory were used."); return 0;
        }
        catch(Exception error){Log("FAIL "+error);return 1;}
        finally{File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"activation-lifecycle-regression-results.txt"),report.ToArray());}
    }
    private static void TestAutoDiscovery()
    {
        using(Panel panel=new Panel()) {
            int discovers=0,connects=0; bool running=false;
            Set(panel.Form,"watchGame",true);
            Set(panel.Form,"gameDiscovery",new Func<int[]>(delegate { discovers++;return running ? new[]{OwnPid} : new int[0]; }));
            Probe(panel.Form,0).Wait();Probe(panel.Form,.1).Wait();
            Check(discovers==1 && connects==0,"idle timer throttles discovery and waits for late launch");
            running=true;
            panel.Connector(delegate {
                connects++;
                var failure=new TaskCompletionSource<StudioSession>();failure.SetException(new IOException("waiting for garage"));return failure.Task;
            });
            Probe(panel.Form,3).Wait();Probe(panel.Form,4).Wait();
            Check(connects==1 && !Get<bool>(panel.Form,"autoProbeBusy"),"menu failure backs off without a concurrent retry");
            CheckLocksReleased(panel.Form,"automatic failure");
            using(Synthetic first=new Synthetic()) {
                panel.Connector(delegate {connects++;return Task.FromResult(first.Session);});
                Probe(panel.Form,20).Wait();Probe(panel.Form,25).Wait();
                Check(connects==2 && Get<StudioSession>(panel.Form,"session")==first.Session,"late garage discovery attaches once and keeps the shared session");
                Check(!first.Camera.Enabled && !first.Session.ShotTiming.Enabled && first.Lighting.Memory.WriteCount==0,"automatic attachment is read-only and never activates F8");
                first.ChangeStage(true);
                Check((bool)Call(panel.Form,"CheckGarageLifecycle",26d) && first.Session.IsDisposed,"leaving releases old garage during auto watch");
            }
            using(Synthetic second=new Synthetic()) {
                var pending=new TaskCompletionSource<StudioSession>();
                panel.Connector(delegate { connects++;return pending.Task; });
                SynchronizationContext prev=SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(new InlineContext());
                try {
                    Task task=Probe(panel.Form,40); Probe(panel.Form,42).Wait();
                    Check(!task.IsCompleted && connects==3 && Get<Button>(panel.Form,"toggle").Enabled,"automatic return does not overlap and allows F8");
                    Activate(panel.Form,OwnPid).Wait();Activate(panel.Form,OwnPid).Wait();
                    Check(Get<bool>(panel.Form,"activateOnConnect") && !Get<Button>(panel.Form,"toggle").Enabled,"F8 while auto-connecting requests activation exactly once");
                    pending.SetResult(second.Session);
                    Check(task.IsCompleted && !task.IsFaulted && second.Camera.Enabled && second.Camera.Fov==50 && connects==3,"reentry finishes once with requested FOV and camera active");
                    panel.CheckNoHooks();panel.Disconnect();
                } finally { SynchronizationContext.SetSynchronizationContext(prev); }
            }
            Set(panel.Form,"watchGame",false);Probe(panel.Form,100).Wait();
            Check(connects==3,"disabled auto-connect suppresses background work");
        }
    }
    private static Task Probe(SafeMainForm form,double now) { return (Task)Call(form,"ProbeGameAsync",now); }
    private static void TestPidChoice()
    {
        Check(SafeMainForm.ChooseActivationPid(null,1,1)==0,"null discovery means no running target");
        Check(SafeMainForm.ChooseActivationPid(new int[]{0,-1},1,1)==0,"invalid candidate PIDs are ignored");
        Check(SafeMainForm.ChooseActivationPid(new int[]{5,5,0},9,9)==5,"one distinct target is selected without stale entered PID");
        Check(SafeMainForm.ChooseActivationPid(new int[]{5,6},6,5)==6,"foreground target wins over entered PID");
        Check(SafeMainForm.ChooseActivationPid(new int[]{5,6},9,5)==5,"entered target selects among multiple games");
        Check(SafeMainForm.ChooseActivationPid(new int[]{5,6},9,8)==-1,"ambiguous targets never connect arbitrarily");
    }
    private static void TestLateStartAndToggle()
    {
        using(Synthetic fixture=new Synthetic())
        using(Panel panel=new Panel())
        {
            int connects=0;Set(panel.Form,"gameDiscovery",new Func<int[]>(delegate{return new int[0];}));
            panel.Connector(delegate{connects++;return Task.FromResult(fixture.Session);});
            Check(!Activate(panel.Form,0).Result && connects==0,"F8 before game launch performs zero connection attempts");
            Check(Get<StudioSession>(panel.Form,"session")==null && fixture.Lighting.Memory.WriteCount==0,"missing game leaves no session and performs zero writes");
            Check(!Get<bool>(panel.Form,"activationInProgress") && Get<object>(panel.Form,"connecting")==null,"missing-game F8 releases activation guard");
            Check(Get<Label>(panel.Form,"status").Text.Contains("F8"),"missing-game state explains retry without PID entry");
            CheckLocksReleased(panel.Form,"missing game");
            Set(panel.Form,"gameDiscovery",new Func<int[]>(delegate{return new int[]{OwnPid};}));
            Check(Activate(panel.Form,0).Result && connects==1,"next F8 discovers a game started after the tool and connects exactly once");
            Check(Get<StudioSession>(panel.Form,"session")==fixture.Session && fixture.Camera.Enabled,"successful F8 mounts its exact session and enables freecam");
            Check(fixture.Camera.Fov==50 && fixture.PublishedFov==50 && fixture.NativeFov==60,"activation publishes FOV fifty without changing native source FOV");
            Check(fixture.Session.ShotTiming.Enabled && fixture.Session.ShotTiming.IsAdvancing,"F8 automatically starts shot timing and allows initial native transition to settle");
            Check(Get<object>(panel.Form,"pidMutex")!=null && Get<object>(panel.Form,"timelineMutex")!=null,"active shared session owns both process locks");
            Check(Get<object>(panel.Form,"padLease")==null,"synthetic activation with input pause disabled creates no lease");
            panel.CheckNoHooks();
            Check(Activate(panel.Form,0).Result && !fixture.Camera.Enabled && connects==1,"connected F8 restores camera without reconnecting");
            Check(fixture.Session.ShotTiming.Enabled,"restoring freecam retains shot timing");
            int before=fixture.Lighting.Memory.WriteCount;
            Activate(panel.Form,0).Wait();
            Check(!fixture.Camera.Enabled && before==fixture.Lighting.Memory.WriteCount,"F8 during native transition waits without premature camera activation");
            fixture.Advance(0,false);fixture.Advance(3,false);
            Check(Activate(panel.Form,0).Result && fixture.Camera.Enabled && fixture.Camera.Fov==50,"F8 re-enables at fifty after transition settles");
            fixture.Camera.Fov=73;
            Check(Activate(panel.Form,0).Result && !fixture.Camera.Enabled,"another F8 restores after user FOV edit");
            Check(Activate(panel.Form,0).Result && fixture.Camera.Enabled && fixture.Camera.Fov==50,"subsequent off/on returns FOV to fifty");
            panel.Disconnect();
            Check(fixture.Session.IsDisposed && !fixture.Session.HasPendingRecovery,"disconnect completes all restoration before releasing ownership");
            Check(fixture.CameraRestored && fixture.PlaybackRestored,"disconnect restores camera, local track, turntable and playback rate");
            CheckLocksReleased(panel.Form,"successful disconnect");
        }
    }
    private static void TestFailedConnectRetry()
    {
        using(Synthetic fixture=new Synthetic())
        using(Panel panel=new Panel())
        {
            int connects=0;
            panel.Connector(delegate{connects++;TaskCompletionSource<StudioSession> failure=new TaskCompletionSource<StudioSession>();failure.SetException(new IOException("synthetic connection failure"));return failure.Task;});
            Check(!Activate(panel.Form,OwnPid).Result && connects==1,"failed asynchronous connector returns a failed activation");
            Check(Get<StudioSession>(panel.Form,"session")==null && Get<object>(panel.Form,"connecting")==null && !Get<bool>(panel.Form,"activationInProgress"),"connection failure clears transient session and activation state");
            Check(fixture.Lighting.Memory.WriteCount==0 && !fixture.Camera.Enabled,"failed connector does not activate or mutate synthetic game");
            CheckLocksReleased(panel.Form,"failed connection");CheckOtherThreadCanOwnLocks("failed connection");
            panel.Connector(delegate{connects++;return Task.FromResult(fixture.Session);});
            Check(Activate(panel.Form,OwnPid).Result && connects==2 && fixture.Camera.Enabled,"F8 retries successfully after a failed connection");
            panel.CheckNoHooks();panel.Disconnect();
        }
    }
    private static void TestBusyActivation()
    {
        using(Synthetic fixture=new Synthetic())
        using(Panel panel=new Panel())
        {
            int connects=0;TaskCompletionSource<StudioSession> connection=new TaskCompletionSource<StudioSession>();
            panel.Connector(delegate{connects++;return connection.Task;});
            SynchronizationContext previous=SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new InlineContext());
            try
            {
                Task<bool> first=Activate(panel.Form,OwnPid);
                Check(!first.IsCompleted && Get<bool>(panel.Form,"activationInProgress") && Get<object>(panel.Form,"connecting")!=null,"pending connection keeps activation guarded");
                Check(!Get<Button>(panel.Form,"toggle").Enabled,"busy connection disables repeated button activation");
                Check(!(bool)Call(panel.Form,"CanUseStudioShortcut",StudioShortcutAction.Activate),"real shortcut predicate rejects F8 while connector is busy before consulting desktop foreground");
                StudioShortcutEdgeBuffer edges=new StudioShortcutEdgeBuffer();
                Func<StudioShortcutAction,bool> busyPermission=delegate(StudioShortcutAction action){return (bool)Call(panel.Form,"CanUseStudioShortcut",action);};
                Func<StudioShortcutAction,bool> idlePermission=delegate{return true;};
                edges.Process(0x100,0x77,busyPermission);edges.Process(0x100,0x77,busyPermission);
                Check(!edges.Consume(StudioShortcutAction.Activate,idlePermission),"F8 pressed during connection queues no deferred activation");
                Task<bool> second=Activate(panel.Form,OwnPid);
                Check(second.IsCompleted && !second.Result && connects==1,"overlapping F8 requests never create a second connector or session");
                Check(fixture.Lighting.Memory.WriteCount==0,"pending connection has made no game writes");
                connection.SetResult(fixture.Session);
                Check(first.IsCompleted && first.Result && connects==1 && fixture.Camera.Enabled,"one connector completion enables exactly the owned camera");
                Check(!Get<bool>(panel.Form,"activationInProgress") && Get<object>(panel.Form,"connecting")==null,"successful completion releases busy and activation guards");
                edges.Process(0x100,0x77,idlePermission);
                Check(!edges.Consume(StudioShortcutAction.Activate,idlePermission) && fixture.Camera.Enabled,"held busy F8 cannot cross connection completion and turn the newly enabled camera off");
                edges.Process(0x101,0x77,idlePermission);edges.Process(0x100,0x77,idlePermission);edges.Process(0x101,0x77,idlePermission);
                Check(edges.Consume(StudioShortcutAction.Activate,idlePermission) && !edges.Consume(StudioShortcutAction.Activate,idlePermission),"releasing busy F8 rearms a subsequent independent activation edge");
            }
            finally{SynchronizationContext.SetSynchronizationContext(previous);}
            panel.CheckNoHooks();panel.Disconnect();
        }
    }
    private static void TestDepartureAndReconnect()
    {
        using(Panel panel=new Panel())
        {
            using(Synthetic old=new Synthetic())
            {
                panel.Connector(delegate{return Task.FromResult(old.Session);});Check(Activate(panel.Form,OwnPid).Result,"departure test first activates old session");
                old.Lighting.SetExposure(1.5f);old.Lighting.SetHeadlamp(4);
                old.ChangeStage(true);
                Check((bool)Call(panel.Form,"CheckGarageLifecycle",1.0),"invalid old stage is caught by garage lifecycle check");
                Check(Get<StudioSession>(panel.Form,"session")==null && old.Session.IsDisposed && !old.Session.HasPendingRecovery,"garage departure disconnects only after old session restoration completes");
                Check(!Get<bool>(panel.Form,"faulted") && !Get<bool>(panel.Form,"recoveringDeparture"),"successful departure clears recovery state");
                Check(old.CameraRestored,"departure restores installed camera interfaces before dropping old session");
                Check(Get<Label>(panel.Form,"status").Text.Contains("F8"),"departure tells user how to reconnect");
                CheckLocksReleased(panel.Form,"garage departure");CheckOtherThreadCanOwnLocks("garage departure");
                panel.CheckNoHooks();
            }
            using(Synthetic next=new Synthetic())
            {
                panel.Connector(delegate{return Task.FromResult(next.Session);});
                Check(Activate(panel.Form,OwnPid).Result && Get<StudioSession>(panel.Form,"session")==next.Session,"next F8 binds a new garage session after departure");
                Check(next.Camera.Enabled && next.Camera.Fov==50 && next.Session.ShotTiming.Enabled,"reconnection repeats full camera and shot-timing startup");
                panel.CheckNoHooks();panel.Disconnect();
            }
        }
    }
    private static void TestDepartureRestoreRetry()
    {
        using(Synthetic fixture=new Synthetic())
        using(Panel panel=new Panel())
        {
            panel.Connector(delegate{return Task.FromResult(fixture.Session);});Check(Activate(panel.Form,OwnPid).Result,"recovery test activates camera");
            fixture.FailCameraWrites();fixture.ChangeStage(true);
            Check((bool)Call(panel.Form,"CheckGarageLifecycle",1.0),"lifecycle attempts restoration when scene becomes invalid");
            Check(Get<StudioSession>(panel.Form,"session")==fixture.Session && fixture.Session.HasPendingRecovery && !fixture.Session.IsDisposed,"failed camera restoration retains exact session and recovery journal");
            Check(Get<bool>(panel.Form,"faulted") && Get<bool>(panel.Form,"recoveringDeparture") && fixture.Camera.Enabled,"failed departure remains faulted and schedules retry");
            Check(Get<object>(panel.Form,"pidMutex")!=null && Get<object>(panel.Form,"timelineMutex")!=null,"failed restore retains both process locks");
            double retry=Get<double>(panel.Form,"nextDepartureRetry");int before=fixture.Lighting.Memory.WriteCount;
            Check((bool)Call(panel.Form,"CheckGarageLifecycle",retry-.01) && fixture.Lighting.Memory.WriteCount==before,"pending departure waits for bounded retry interval");
            fixture.RestoreCameraWrites();
            Check((bool)Call(panel.Form,"CheckGarageLifecycle",retry+.01),"later lifecycle tick retries restoration");
            Check(Get<StudioSession>(panel.Form,"session")==null && fixture.Session.IsDisposed && !fixture.Session.HasPendingRecovery,"successful retry releases old session rather than discarding pending work");
            Check(!Get<bool>(panel.Form,"faulted") && !Get<bool>(panel.Form,"recoveringDeparture") && fixture.CameraRestored,"successful retry clears fault and restores original interfaces");
            CheckLocksReleased(panel.Form,"recovery retry");CheckOtherThreadCanOwnLocks("recovery retry");
        }
    }
    private static void TestHintsPreference()
    {
        using(Panel panel=new Panel())
        {
            Check(Get<bool>(panel.Form,"shortcutHintsVisible"),"shortcut hints default to enabled");
            Call(panel.Form,"ToggleShortcutHints");
            Check(!Get<bool>(panel.Form,"shortcutHintsVisible") && Get<Label>(panel.Form,"status").Text.Contains("-"),"main-keyboard minus toggles hint preference and provides recovery key");
            using(Synthetic first=new Synthetic())
            {
                panel.Connector(delegate{return Task.FromResult(first.Session);});Check(Activate(panel.Form,OwnPid).Result,"hidden hints do not block F8 activation");
                Check(!Get<bool>(panel.Form,"shortcutHintsVisible"),"connection respects hidden hint preference");panel.Disconnect();
                Check(!Get<bool>(panel.Form,"shortcutHintsVisible"),"disconnect retains user hint preference");
            }
            using(Synthetic next=new Synthetic())
            {
                panel.Connector(delegate{return Task.FromResult(next.Session);});Check(Activate(panel.Form,OwnPid).Result,"reconnect works while hints remain hidden");
                Check(!Get<bool>(panel.Form,"shortcutHintsVisible"),"reconnection does not force shortcut overlay visible");
                Call(panel.Form,"ToggleShortcutHints");Check(Get<bool>(panel.Form,"shortcutHintsVisible"),"another minus action restores shortcut hints independently of HUD");
                Check(!next.Session.Hud.Enabled && next.Camera.Enabled,"hint toggle changes neither HUD visibility nor freecam state");
                panel.Disconnect();
            }
        }
    }
    private sealed class InlineContext:SynchronizationContext
    {public override void Post(SendOrPostCallback callback,object state){callback(state);}}
    private sealed class Panel:IDisposable
    {
        internal readonly SafeMainForm Form=new SafeMainForm(false);
        internal Panel(){Get<System.Windows.Forms.Timer>(Form,"timer").Stop();Get<CheckBox>(Form,"pauseDriving").Checked=false;Set(Form,"gameDiscovery",new Func<int[]>(delegate{return new int[]{OwnPid};}));}
        internal void Connector(Func<Task<StudioSession>> value)
        {Set(Form,"sessionConnector",new Func<int,IProgress<string>,CancellationToken,Task<StudioSession>>(delegate(int target,IProgress<string> progress,CancellationToken token){if(target!=OwnPid)throw new InvalidOperationException("fixture connection must use this process");return value();}));}
        internal void CheckNoHooks(){Check(!Form.Visible && Get<object>(Form,"hudShortcutHook")==null && Get<object>(Form,"studioShortcuts")==null,"hidden fixture UI installs no global shortcut hook");}
        internal void Disconnect(){Check((bool)Call(Form,"Disconnect"),"explicit fixture disconnect succeeds");}
        public void Dispose(){try{if(Get<StudioSession>(Form,"session")!=null)Call(Form,"Disconnect");}finally{Call(Form,"ReleaseLock");Form.Dispose();}}
    }
    private sealed class Synthetic:IDisposable
    {
        private readonly object fixture;
        internal readonly CameraController Camera;
        internal readonly GameBackend Lighting;
        internal readonly StudioSession Session;
        internal Synthetic()
        {
            Type type=typeof(UiRegression).GetNestedType("Fixture",BindingFlags.NonPublic);
            fixture=Activator.CreateInstance(type,Hidden,null,new object[0],null);
            Camera=Get<CameraController>(fixture,"Camera");Lighting=Get<GameBackend>(fixture,"Lighting");Session=Get<StudioSession>(fixture,"Session");
            Call(fixture,"SetFreecam",false);Call(fixture,"PrepareCameraEnable");
        }
        internal float PublishedFov{get{return Property<float>("PublishedFov");}}
        internal float NativeFov{get{return Property<float>("NativeFov");}}
        internal bool CameraRestored{get{return Property<bool>("CameraRestored");}}
        internal bool PlaybackRestored{get{return Property<bool>("PlaybackRestored");}}
        private T Property<T>(string name){return (T)fixture.GetType().GetProperty(name,Hidden).GetValue(fixture,null);}
        internal void Advance(double now,bool paused){Call(fixture,"AdvanceTiming",now,paused);}
        internal void ChangeStage(bool invalid){ulong stage=Get<ulong>(Camera,"stage"),impl=Get<ulong>(Camera,"stageImpl");Marshal.WriteInt64(new IntPtr(unchecked((long)(stage+8))),unchecked((long)(impl+(invalid?8UL:0UL))));}
        internal void FailCameraWrites(){Call(fixture,"FailCameraWrites");}
        internal void RestoreCameraWrites(){Call(fixture,"RestoreCameraWrites");}
        public void Dispose(){RestoreCameraWrites();((IDisposable)fixture).Dispose();}
    }
    private static Task<bool> Activate(SafeMainForm form,int preferred){return (Task<bool>)Call(form,"ActivateCameraAsync",preferred);}
    private static void CheckLocksReleased(SafeMainForm form,string context)
    {Check(Get<object>(form,"pidMutex")==null && Get<object>(form,"timelineMutex")==null,"both locks are released after "+context);}
    private static void CheckOtherThreadCanOwnLocks(string context)
    {
        bool acquired=false;Exception failure=null;
        Thread thread=new Thread(delegate()
        {
            try
            {
                using(Mutex pid=new Mutex(false,"Local\\GT7GarageStudio.PID_"+OwnPid))
                using(Mutex camera=new Mutex(false,"Local\\TuberGT7GarageCamera1171-"+OwnPid))
                {
                    bool a=false,b=false;
                    try{try{a=pid.WaitOne(0);}catch(AbandonedMutexException){a=true;}try{b=camera.WaitOne(0);}catch(AbandonedMutexException){b=true;}acquired=a&&b;}
                    finally{if(b)camera.ReleaseMutex();if(a)pid.ReleaseMutex();}
                }
            }
            catch(Exception error){failure=error;}
        });thread.IsBackground=true;thread.Start();Check(thread.Join(3000) && failure==null && acquired,"another thread can acquire both locks after "+context);
    }
    private static T Get<T>(object value,string name){return (T)value.GetType().GetField(name,Hidden).GetValue(value);}
    private static void Set(object value,string name,object data){value.GetType().GetField(name,Hidden).SetValue(value,data);}
    private static object Call(object value,string name,params object[] args)
    {try{return value.GetType().GetMethod(name,Hidden).Invoke(value,args);}catch(TargetInvocationException error){throw error.InnerException;}}
    private static void Check(bool pass,string text){checks++;if(!pass)throw new InvalidOperationException(text);Log("PASS "+text);}
    private static void Log(string line){report.Add(line);Console.WriteLine(line);}
}
