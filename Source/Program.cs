using System;
using System.IO;
using System.Threading;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using GT7Freecam;

namespace GT7GarageStudio
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0)
            {
                try
                {
                    Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
                    Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });
                }
                catch { }
            }
            if (args.Length > 0 && args[0] == "--self-test") return SelfTest();
            if (args.Length==1 && (args[0]=="--check-update" || args[0]=="--verify-release")) {
                try {
                    StudioUpdate latest=StudioUpdate.Latest(CancellationToken.None);
                    Console.WriteLine("Current "+StudioUpdate.Current+" / latest "+latest.Version);
                    if(args[0]=="--verify-release") {
                        byte[] payload=latest.Download(CancellationToken.None);
                        Console.WriteLine("Signature and SHA-256 verified: "+StudioUpdate.Digest(payload));
                    }
                    return 0;
                } catch(Exception error) { Console.Error.WriteLine(error.Message);return 1; }
            }
            SafeMainForm.ConfigureDisplay();
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            string[] previews={"--render-preview","--render-lights-preview","--render-keys-preview","--render-settings-preview"};
            int page=args.Length>=2 ? Array.IndexOf(previews,args[0]) : -1;
            if (page>=0)
            {
                if(args.Length==3) {
                    int percent;
                    if(!Int32.TryParse(args[2],out percent) || percent<100 || percent>300) return 2;
                    Ink.Scale=percent/100f;
                }
                using(SafeMainForm form=new SafeMainForm(false)) { form.SelectPage(page); form.SavePreview(args[1]); }
                return 0;
            }
            string installedPath=Application.ExecutablePath;
            bool restart=false;
            using (InstanceLocks instance = new InstanceLocks())
            {
                if (!instance.Acquired)
                {
                    string busy = "已有工作室或自由摄像机面板正在运行，请先关闭旧工具，再启动集成版。";
                    if (args.Length > 0 && args[0] == "--inspect") Console.Error.WriteLine(busy);
                    else MessageBox.Show(busy, "GT7 车库集成工作室", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 2;
                }
                if (args.Length == 2 && args[0] == "--inspect")
                {
                    try
                    {
                        int target = Int32.Parse(args[1]);
                        using (StudioSession session = StudioSession.Connect(target, AppDomain.CurrentDomain.BaseDirectory, new Progress<string>(), CancellationToken.None))
                        {
                            GameBackend backend = session.Lighting;
                            Pose pose = session.Camera.CurrentPose;
                            LightCapabilities equipment = LightCapabilities.Read(backend);
                            Console.WriteLine(new JavaScriptSerializer().Serialize(new { pid = target, read_only = true,
                                component = "0x" + backend.Binding.Component.ToString("X"), camera = "0x" + session.Camera.SourceAddress.ToString("X"),
                                fov = pose.Fov, up_length = pose.Up.Length, exposure = backend.Exposure, scene_valid = session.SceneValid(),
                                headlamp = backend.HeadlampMode, turn = backend.TurnMode, rear_fog = backend.RearFogOn,
                                brake_lights = backend.BrakeLightOn, reverse_lights = backend.ReverseLightOn,
                                front_fog = backend.FrontFogOn, flash_lights = backend.FlashLightOn,
                                special_lights = backend.SpecialLightOn, ranking_light_position = backend.RankingLightPosition,
                                light_equipment = new { car_code = equipment.CarCode, fog = equipment.Fog.ToString(), rain = equipment.Rain.ToString(),
                                    rank = equipment.Rank.ToString(), flash = equipment.Flash.ToString(), special = equipment.Special.ToString(), note = equipment.Description },
                                freecam_available = true, camera_enabled = session.Camera.Enabled, game_write_count = backend.Memory.WriteCount }));
                            return backend.Memory.WriteCount == 0 && !session.Camera.Enabled ? 0 : 5;
                        }
                    }
                    catch (Exception error) { Console.Error.WriteLine(new JavaScriptSerializer().Serialize(new { error = error.Message })); return 1; }
                }
                if (args.Length > 0 && args[0] == "--recover") return RecoverCamera(args);
                using (SafeMainForm form = new SafeMainForm(!(args.Length > 0 && args[0] == "--no-auto-connect")))
                {
                    if (args.Length == 2 && args[0] == "--connect") form.ConnectWhenShown(Int32.Parse(args[1]));
                    Application.Run(form);
                    restart=form.FinishUpdate();
                }
            }
            if(restart) {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(installedPath) {
                    UseShellExecute=false, WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory }); }
                catch(Exception ex) { MessageBox.Show("已安装，请手动重新打开车库相机。\n"+ex.Message); }
            }
            return 0;
        }
        private sealed class InstanceLocks : IDisposable
        {
            private readonly System.Collections.Generic.List<Mutex> owned = new System.Collections.Generic.List<Mutex>();
            internal bool Acquired { get; private set; }
            internal InstanceLocks()
            {
                foreach (string name in new string[] { "Local\\GT7GarageStudio.Main", "Local\\GT7FreecamController" })
                {
                    Mutex mutex = new Mutex(false, name); bool acquired;
                    try { acquired = mutex.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired) { mutex.Dispose(); Dispose(); return; }
                    owned.Add(mutex);
                }
                Acquired = true;
            }
            public void Dispose()
            {
                for (int i = owned.Count - 1; i >= 0; --i) { owned[i].ReleaseMutex(); owned[i].Dispose(); }
                owned.Clear(); Acquired = false;
            }
        }
        private static int RecoverCamera(string[] args)
        {
            string message; int result = 0;
            try
            {
                string logs = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                string[] records = args.Length > 1 ? new string[] { args[1] } : Directory.Exists(logs) ? Directory.GetFiles(logs, "camera-*.xml") : new string[0];
                Array.Sort(records, StringComparer.OrdinalIgnoreCase); Array.Reverse(records);
                int restored = 0; string lastError = "";
                foreach (string record in records)
                {
                    try { if (CameraController.Recover(record) == "已还原车库摄像机。") restored++; }
                    catch (Exception error) { lastError = error.Message; }
                }
                message = lastError.Length > 0 ? "恢复检查：" + lastError : restored > 0 ? "已还原游戏摄像机。" : "当前没有需要恢复的摄像机修改。";
                if (lastError.Length > 0) result = 1;
            }
            catch (Exception error) { message = "恢复失败：" + error.Message; result = 1; }
            MessageBox.Show(message, "GT7 车库集成工作室", MessageBoxButtons.OK, result == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            return result;
        }
        private static int SelfTest()
        {
            uint original = 0x12345678, mask = 0x80000, changed = (original & ~mask) | mask;
            uint unrelated = changed ^ 0x40, restored = (unrelated & ~mask) | (original & mask);
            if ((restored & 0x40) != (unrelated & 0x40) || (restored & mask) != (original & mask)) return 1;
            uint lampMask = 0x1C000, packed = 0x9C000905;
            uint mode = (packed & ~lampMask) | (4U << 14);
            if (((mode & lampMask) >> 14) != 4 || (mode & ~lampMask) != (packed & ~lampMask)) return 2;
            Vec3 f = new Vec3(0, 0, -1), up = new Vec3(0, 1, 0);
            Vec3 rotated = Vec3.Rotate(f, up, (float)Math.PI / 2);
            if (Math.Abs(rotated.Length - 1) > .0001f || Math.Abs(Vec3.Dot(rotated, up)) > .0001f) return 3;
            Features config = Features.Load(AppDomain.CurrentDomain.BaseDirectory);
            if (config == null || !config.exposure) return 4;
            Console.WriteLine(new JavaScriptSerializer().Serialize(new { passed = 4, tests = new string[] { "masked restore preserves concurrent unrelated flag", "headlamp bitfield retains unrelated data", "camera rotation preserves vector length and orthogonality", "reviewed feature metadata loads" } }));
            return 0;
        }
    }
}
