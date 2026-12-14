using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GT7GarageStudio
{
    internal sealed partial class SafeMainForm
    {
        private readonly Label updateNote=new StudioLabel();
        private readonly Button checkUpdate=new StudioButton();
        private readonly CancellationTokenSource networkStop=new CancellationTokenSource();
        private StudioUpdate offered;
        private byte[] verifiedUpdate;
        private bool updateBusy;
        private void BuildUpdatePanel(Panel panel)
        {
            LabelAt(panel,"GT7 车库相机   v"+StudioUpdate.Current.ToString(3),8,37,218,32);
            ButtonAt(panel,checkUpdate,"检查更新",Mark.None,Finish.Default,239,36,126,34);
            Note(panel,updateNote,"启动时自动检查新版本",8,71,356,35);
            checkUpdate.Click+=delegate {
                if(offered==null) CheckForUpdate(true); else DownloadUpdate();
            };
            Disposed+=StopUpdateChecks;
        }
        private void StopUpdateChecks(object sender,EventArgs args)
        {
            // Close() and the main using block can both raise Disposed.
            // Detach before cancellation, including during a reentrant close.
            Disposed-=StopUpdateChecks;
            try { networkStop.Cancel(); }
            finally { networkStop.Dispose(); }
        }
        private async void CheckForUpdate(bool manual)
        {
            if(updateBusy || closing) return;
            updateBusy=true; checkUpdate.Enabled=false;updateNote.Text="正在检查 GitHub 发行版…";
            CancellationToken token=networkStop.Token;
            try {
                StudioUpdate latest=await Task.Run(()=>StudioUpdate.Latest(token),token);
                if(token.IsCancellationRequested || closing) return;
                offered=latest.Version>StudioUpdate.Current ? latest : null;
                if(offered==null) updateNote.Text="已是最新版本";
                else {
                    checkUpdate.Text="更新至 "+latest.Version;
                    updateNote.Text="发现新版本，点击更新并重启车库相机";
                    if(!manual && session==null && connecting==null) status.Text="发现新版本 v"+latest.Version+"，可在设置中更新。";
                }
            } catch(Exception error) {
                if(!token.IsCancellationRequested && !closing)
                    updateNote.Text=error is InvalidDataException ? error.Message : "暂时无法检查更新，可稍后重试";
            } finally {
                updateBusy=false;
                if(!IsDisposed) checkUpdate.Enabled=true;
            }
        }
        private async void DownloadUpdate()
        {
            if(updateBusy || offered==null || closing) return;
            updateBusy=true;checkUpdate.Enabled=false;
            CancellationToken token=networkStop.Token;
            try {
                updateNote.Text="正在下载并验证新版…";
                byte[] bytes=await Task.Run(()=>offered.Download(token),token);
                if(token.IsCancellationRequested || closing) return;
                if(MessageBox.Show(this,"已验证 v"+offered.Version+"。现在还原游戏状态、安装更新并重启车库相机？",
                    "安装更新",MessageBoxButtons.OKCancel,MessageBoxIcon.Information)!=DialogResult.OK) {
                    updateNote.Text="已取消，可随时重试";return;
                }
                // The normal close path must finish all recovery first. A failed
                // restore clears the staged install and keeps the panel open.
                verifiedUpdate=bytes;
                Close();
            } catch(Exception error) {
                verifiedUpdate=null;
                if(!token.IsCancellationRequested && !closing) updateNote.Text="更新未安装，"+error.Message;
            } finally { updateBusy=false; if(!IsDisposed) checkUpdate.Enabled=true; }
        }
        internal bool FinishUpdate()
        {
            if(verifiedUpdate==null || offered==null || session!=null || connecting!=null || !closing) return false;
            try { offered.InstallHere(verifiedUpdate);return true; }
            catch(Exception ex) {
                MessageBox.Show("更新未安装。请检查目录写入权限，重新打开程序后重试。\n"+ex.Message,
                    "GT7 车库相机",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                return false;
            }
        }
    }
}
