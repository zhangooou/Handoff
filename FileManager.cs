using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace LanHandoff
{
    internal sealed partial class MainForm
    {
        private async void OfferFiles(string[] files,Transfers selected=null,string name=null,Point? point=null,int display=0)
        {
            var target=selected??_transfers;
            if(!Connected(target)) return;
            if(!Visible) ShowFromTray();
            try
            {
                string recipient=name??(Current==null?"Основной ПК":Current.Device.Caption);
                var job=await Task.Run(()=>FileJob.Create(files));
                if(!Connected(target) || !Ask(recipient+"  ·  Отправить «"+job.Label+"» ("+FormatSize(job.Total)+")?")) return;
                if(point.HasValue){job.DropX=point.Value.X;job.DropY=point.Value.Y;job.Display=display;}
                target.Files.Start(job);
                SetStatus("Ожидание ответа · "+job.Label,false);
                FileManager();
            }
            catch(Exception ex){ SetStatus(ex.Message,true); }
        }

        private void BindFiles(Transfers transfer,string name)
        {
            var pipe=transfer.Files;
            int last=Environment.TickCount-100;
            pipe.Marker=(x,y,d)=>
            {
                if(unchecked(Environment.TickCount-last)<25) return;
                last=Environment.TickCount;
                Post(delegate {if(Connected(transfer) && pipe.Allowed()) DropMarker(x,y,d);});
            };
            pipe.Offer=job=>Post(async delegate
            {
                if(!Connected(transfer) || pipe.Active!=job) return;
                string explorer=ExplorerAt(job);
                if(!Visible) ShowFromTray();
                string path=null;
                try
                {
                    var prompt=name+"  ·  "+job.Label+"  ·  "+FormatSize(job.Total);
                    if(job.Resuming)
                    {
                        if(Ask(prompt+"\nПродолжить в "+job.Destination+"?"))
                        {
                            SetStatus("Проверяю SHA-256 сохранённой части…",false);
                            await Task.Run(()=>job.VerifyCheckpoint());
                            if(pipe.Active!=job || !Connected(transfer)) { job.Close(); return; }
                            path=job.Destination;
                        }
                    }
                    else if(explorer!=null)
                    {
                        string chosen=Path.Combine(explorer,job.Folder?"LanHandoff "+DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"):job.Label);
                        if(Ask(prompt+"\n\nСохранить в Проводнике?\n"+chosen)) path=chosen;
                    }
                    else if(job.Folder)
                    {
                        using(var folder=new FolderBrowserDialog {Description=prompt+"\nВыберите папку для сохранения новой подборки."})
                            if(folder.ShowDialog(this)==DialogResult.OK)
                                path=Path.Combine(folder.SelectedPath,"LanHandoff "+DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));
                    }
                    else using(var save=new SaveFileDialog {Title=prompt,FileName=job.Label,AddExtension=false,RestoreDirectory=true})
                        if(save.ShowDialog(this)==DialogResult.OK) path=save.FileName;
                    pipe.Accept(job,path);
                    if(path!=null && Connected(transfer)) FileManager();
                }
                catch(Exception ex)
                {
                    if(pipe.Active==job) pipe.Cancel();
                    else job.Close();
                    SetStatus(ex.Message,true);
                }
            });
            pipe.Finished=(job,ok,detail)=>Post(delegate
            {
                RecordTransfer(new TransferRecord {Name=job.Label,Size=job.Total,Peer=name,Sending=job.Sending,Success=ok,Utc=DateTime.UtcNow});
                Notify(detail+" · "+job.Label);
                SetStatus(detail+" · "+job.Label,!ok);
            });
        }

        private Form _filesWindow;
        private bool _verifying;

        private async void RetryFile(FilePipe pipe,FileJob job)
        {
            if(_verifying || pipe==null || job==null || !job.Sending) return;
            if(!Ask("Проверить и продолжить передачу «"+job.Label+"» тому же ПК?")) return;
            _verifying=true;
            try
            {
                SetStatus("Проверяю SHA-256 исходных данных…",false);
                await Task.Run(()=>pipe.Retry(job));
            }
            catch(Exception ex){ if(!IsDisposed) MessageBox.Show(this,ex.Message,"Передачи"); }
            finally { _verifying=false; }
        }

        private IEnumerable<DeviceOptions> PendingDevices()
        {
            if(_store==null) yield break;
            foreach(var device in _store.Devices)
                if(device.Options.Resume.Peek!=null) yield return device.Options;
            if(_store.Prefs.Controller.Resume.Peek!=null) yield return _store.Prefs.Controller;
        }
        private IEnumerable<Transfers> AllTransfers()
        {
            for(int i=0;i<4;i++) if(_screens[i]!=null) yield return _screens[i].Client.Transfers;
            if(_server!=null) yield return _server.Transfers;
        }

        private void FileManager()
        {
            if(_filesWindow!=null && !_filesWindow.IsDisposed) { _filesWindow.Activate(); return; }
            var box=_filesWindow=new Form {Text="Передачи",BackColor=Canvas,ForeColor=Ink,Font=Face(10),StartPosition=FormStartPosition.CenterParent,
                FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,ClientSize=new Size(580,302)};
            var list=new ComboBox {Left=20,Top=20,Width=540,DropDownStyle=ComboBoxStyle.DropDownList,BackColor=PanelInk,ForeColor=Ink};
            box.Controls.Add(list);
            var status=Caption(box,"",12,Ink,true);
            status.SetBounds(20,64,540,35);
            var bar=new ProgressBar {Left=20,Top=110,Width=540,Height=10,Maximum=1000};
            box.Controls.Add(bar);
            var speed=Caption(box,"",10,Muted);
            speed.SetBounds(20,131,540,34);
            var jobs=new List<FilePipe>();
            var visible=new List<FileJob>();
            Func<FilePipe> selected=()=>list.SelectedIndex>=0 && list.SelectedIndex<jobs.Count?jobs[list.SelectedIndex]:null;
            var owners=new List<DeviceOptions>();
            Func<DeviceOptions> owner=()=>list.SelectedIndex>=0 && list.SelectedIndex<owners.Count?owners[list.SelectedIndex]:null;
            var pause=Command(box,"Пауза",null,delegate
            {
                var p=selected();
                if(p==null) return;
                if(p.Active!=null) p.Toggle();
                else if(owner()!=null) RetryFile(p,owner().Resume.Peek);
            });
            pause.SetBounds(20,207,145,40);
            var cancel=Command(box,"Отменить",null,delegate
            {
                var p=selected();
                var slot=owner();
                if(list.SelectedIndex<0 || list.SelectedIndex>=visible.Count) return;
                var job=visible[list.SelectedIndex];
                if(job.Suspended && !Ask(p==null
                    ? "Удалить прогресс на этом ПК? На другом ПК передачу нужно будет отменить отдельно."
                    : "Отменить передачу и удалить сохранённый прогресс на обоих ПК?")) return;
                if(p!=null) p.Discard(job);
                else if(slot!=null && slot.Resume.Claim(job.Id)==job) job.Close();
            });
            cancel.SetBounds(175,207,130,40);
            Command(box,"История",null,ShowHistory).SetBounds(420,207,140,40);
            var timer=new Timer {Interval=250};
            Action refresh=delegate
            {
                var previous=selected();
                var active=new List<FilePipe>();
                owners.Clear();
                var now=new List<FileJob>();
                foreach(var transfer in AllTransfers())
                {
                    if(transfer==null) continue;
                    var job=transfer.Files.Active;
                    if(job==null) continue;
                    active.Add(transfer.Files); owners.Add(transfer.Access); now.Add(job);
                }
                foreach(var o in PendingDevices())
                {
                    var pending=o.Resume.Peek;
                    if(pending==null) continue;
                    var connected=System.Linq.Enumerable.FirstOrDefault(AllTransfers(),t=>t!=null && t.Access==o && t.Files.Checkpoints==o.Resume);
                    active.Add(connected==null?null:connected.Files); owners.Add(o); now.Add(pending);
                }
                jobs=active;
                if(!System.Linq.Enumerable.SequenceEqual(now,visible))
                {
                    list.Items.Clear(); jobs=active; visible=now;
                    foreach(var job in visible)
                    {
                        list.Items.Add(job==null?"Завершено":(job.Sending?"↑   ":"↓   ")+job.Label);
                    }
                    if(jobs.Count>0) list.SelectedIndex=Math.Max(0,jobs.IndexOf(previous));
                }
                var current=selected();
                var j=list.SelectedIndex>=0 && list.SelectedIndex<visible.Count?visible[list.SelectedIndex]:null;
                cancel.Enabled=j!=null && !_verifying;
                pause.Enabled=j!=null && !_verifying && current!=null && (j.Approved || j.Suspended && j.Sending);
                pause.Text=j!=null && (j.Paused || j.Suspended)?"Продолжить":"Пауза";
                bar.Value=j==null || j.Total==0?0:(int)(j.Done*1000.0/j.Total);
                status.Text=_verifying?"Проверяю данные…":j==null?"Нет активных передач":j.Suspended?"Прервано · "+FormatSize(j.Done)+" из "+FormatSize(j.Total):!j.Approved?"Ожидание подтверждения":
                    FormatSize(j.Done)+" из "+FormatSize(j.Total)+"    ·    "+bar.Value/10+" %";
                long rate=j==null?0:(long)(j.Done/Math.Max(0.01,j.Clock.Elapsed.TotalSeconds));
                speed.Text=j==null?"":j.Suspended?(current==null?"Ожидание подключения к сохранённому ПК":j.Sending?"Можно продолжить после проверки файлов":"Ожидание запроса отправителя"):j.Paused?"На паузе":rate==0?"":FormatSize(rate)+"/с     ·     Осталось около "+Math.Ceiling((j.Total-j.Done)/(double)rate)+" с";
            };
            timer.Tick+=delegate {refresh();};
            box.FormClosed+=delegate {timer.Dispose();};
            refresh(); timer.Start(); box.Show(this);
        }
    }
}
