using System;
using System.Drawing;
using System.Windows.Forms;

namespace GT7GarageStudio
{
    internal sealed partial class SafeMainForm
    {
        private readonly CheckBox shotTimingToggle = new StudioSwitch();
        private readonly NumericUpDown shotMinutes = new StudioNumber();
        private readonly Button nextShot = new StudioButton();
        private readonly Label shotTimingStatus = new StudioLabel();

        private void BuildShotTimingPanel()
        {
            Panel timing=pages[0]; Section(timing,"自动镜头设置",140);
            shotTimingToggle.Text="延长镜头停留"; ((StudioSwitch)shotTimingToggle).Symbol=Mark.Timer; Put(timing,shotTimingToggle,0,171,368,32);
            shotTimingToggle.CheckedChanged += delegate
            {
                if (updating || session == null) return;
                Act(delegate
                {
                    if (shotTimingToggle.Checked) session.ShotTiming.Start(TimeSpan.FromMinutes((double)shotMinutes.Value));
                    else { CancelControllerShotSwitch(); ShowRestore(session.ShotTiming.Stop(), "已恢复自动镜头的原始播放速度。"); }
                    RefreshShotTimingValues(); RefreshEnabled();
                });
            };
            StudioLabel duration=(StudioLabel)LabelAt(timing,"停留时间",0,204,205,32); duration.ForeColor=Ink.Muted; duration.Symbol=Mark.Clock;
            Number(shotMinutes,"每镜头分钟数",204,1,240,0,1,60);
            shotMinutes.ValueChanged += delegate
            {
                if (!updating && session != null && session.ShotTiming.Enabled)
                    Act(delegate { session.ShotTiming.SetDuration(TimeSpan.FromMinutes((double)shotMinutes.Value)); RefreshShotTimingValues(); });
            };
            ButtonAt(timing,nextShot,"下一镜头",Mark.Next,Finish.Item,0,238,115,32);
            nextShot.Click+=delegate { Act(delegate { session.ShotTiming.NextShot(); RefreshShotTimingValues(); RefreshEnabled(); }); };
            Note(timing,shotTimingStatus,"",119,235,239,40);
            shotTimingStatus.TextAlign=ContentAlignment.MiddleRight;
        }
        private void RefreshShotTimingValues()
        {
            bool previous = updating; updating = true;
            try
            {
                shotTimingToggle.Checked = session != null && session.ShotTiming.Enabled;
                shotTimingStatus.Text = session == null || (!session.ShotTiming.Enabled && !session.ShotTiming.IsAdvancing) ? "自由相机启用期间暂停计时" : session.ShotTiming.StatusText;
                if (session != null && session.ShotTiming.Enabled && !session.ShotTiming.IsAdvancing)
                    shotTimingStatus.Text = (session.ShotTiming.Paused ? "自由相机已暂停计时" : "当前自动镜头停留中") + "\n剩余 " + session.ShotTiming.Remaining.ToString(@"hh\:mm\:ss");
            }
            finally { updating = previous; }
        }
        private void RefreshShotTimingEnabled(bool ready, bool busy)
        {
            bool linked = session != null;
            shotTimingToggle.Enabled = ready || (linked && session.ShotTiming.Enabled && !busy);
            shotMinutes.Enabled = !busy && !faulted;
            nextShot.Enabled = ready && session.ShotTiming.Enabled && !session.ShotTiming.IsAdvancing && !camera.Enabled && !nativeSwitchInProgress;
            if (!linked) RefreshShotTimingValues();
        }
    }
}
