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
            pipe.Offer=job=>Post(delegate
            {
                if(!Connected(transfer) || pipe.Active!=job) return;
                string explorer=ExplorerAt(job);
                if(!Visible) ShowFromTray();
                string path=null;
                try
                {
                    var prompt=name+"  ·  "+job.Label+"  ·  "+FormatSize(job.Total);
                    if(explorer!=null)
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
                catch(Exception ex){ pipe.Cancel(); SetStatus(ex.Message,true); }
            });
            pipe.Finished=(job,ok,detail)=>Post(delegate
            {
                RecordTransfer(new TransferRecord {Name=job.Label,Size=job.Total,Peer=name,Sending=job.Sending,Success=ok,Utc=DateTime.UtcNow});
                Notify(detail+" · "+job.Label);
                SetStatus(detail+" · "+job.Label,!ok);
            });
        }

        private Form _filesWindow;
        private IEnumerable<Transfers> AllTransfers()
        {
            for(int i=0;i<4;i++) if(_screens[i]!=null) yield return _screens[i].Client.Transfers;
            if(_server!=null) yield return _server.Transfers;
        }

        private void FileManager()
        {
            if(_filesWindow!=null && !_filesWindow.IsDisposed) { _filesWindow.Activate(); return; }
            var box=_filesWindow=new Form {Text="Передачи",BackColor=Canvas,ForeColor=Ink,Font=Face(10),StartPosition=FormStartPosition.CenterParent,
                FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,ClientSize=new Size(580,278)};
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
            var pause=Command(box,"Пауза",null,delegate {var p=selected(); if(p!=null) p.Toggle();});
            pause.SetBounds(20,207,145,40);
            var cancel=Command(box,"Отменить",null,delegate {var p=selected(); if(p!=null) p.Cancel();});
            cancel.SetBounds(175,207,130,40);
            Command(box,"История",null,ShowHistory).SetBounds(420,207,140,40);
            var timer=new Timer {Interval=250};
            Action refresh=delegate
            {
                var previous=selected();
                var active=new List<FilePipe>();
                foreach(var transfer in AllTransfers()) if(transfer!=null && transfer.Files.Active!=null) active.Add(transfer.Files);
                var now=active.ConvertAll(p=>p.Active);
                if(!System.Linq.Enumerable.SequenceEqual(now,visible))
                {
                    list.Items.Clear(); jobs=active; visible=now;
                    foreach(var p in jobs)
                    {
                        var job=p.Active;
                        list.Items.Add(job==null?"Завершено":(job.Sending?"↑   ":"↓   ")+job.Label);
                    }
                    if(jobs.Count>0) list.SelectedIndex=Math.Max(0,jobs.IndexOf(previous));
                }
                var current=selected();
                var j=current==null?null:current.Active;
                cancel.Enabled=j!=null;
                pause.Enabled=j!=null && j.Approved;
                pause.Text=j!=null && j.Paused?"Продолжить":"Пауза";
                bar.Value=j==null || j.Total==0?0:(int)(j.Done*1000.0/j.Total);
                status.Text=j==null?"Нет активных передач":!j.Approved?"Ожидание подтверждения":
                    FormatSize(j.Done)+" из "+FormatSize(j.Total)+"    ·    "+bar.Value/10+" %";
                long rate=j==null?0:(long)(j.Done/Math.Max(0.01,j.Clock.Elapsed.TotalSeconds));
                speed.Text=j==null?"":j.Paused?"На паузе":rate==0?"":FormatSize(rate)+"/с     ·     Осталось около "+Math.Ceiling((j.Total-j.Done)/(double)rate)+" с";
            };
            timer.Tick+=delegate {refresh();};
            box.FormClosed+=delegate {timer.Dispose();};
            refresh(); timer.Start(); box.Show(this);
        }
    }
}
