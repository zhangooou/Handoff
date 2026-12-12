using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed partial class MainForm
    {
        private void Diagnostics()
        {
            using(var f=Dialog("Диагностика",640,625))
            using(var timer=new Timer {Interval=1000})
            {
                var title=Caption(f,"",14,Ink,true);
                title.SetBounds(22,18,598,40);
                var details=Caption(f,"",10,Muted);
                details.SetBounds(22,58,598,30);
                var totals=Caption(f,"",10,Ink,true);
                totals.SetBounds(22,254,598,34);
                var graph=Add(f,new Panel {BackColor=PanelInk});
                graph.SetBounds(22,101,596,148);
                var log=Add(f,new ListBox {BackColor=PanelInk,ForeColor=Ink,BorderStyle=BorderStyle.None,HorizontalScrollbar=true});
                log.SetBounds(22,367,596,218);
                Caption(f,"Журнал подключений",12,Ink,true).SetBounds(22,314,420,35);
                Command(f,"Очистить",null,delegate
                {
                    _store.Prefs.Events.Clear();SavePreferences();log.Items.Clear();
                }).SetBounds(486,313,130,36);
                double[] samples=new double[0];
                graph.Paint+=(sender,e)=>
                {
                    var g=e.Graphics;
                    g.SmoothingMode=SmoothingMode.AntiAlias;
                    double peak=10;
                    foreach(double d in samples) peak=Math.Max(peak,d);
                    using(var pen=new Pen(Line))
                        for(int j=0;j<4;j++) g.DrawLine(pen,14,24+j*34,582,24+j*34);
                    if(samples.Length<2)
                    {
                        TextRenderer.DrawText(g,"Для графика нужны два измерения",graph.Font,graph.ClientRectangle,Muted,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                        return;
                    }
                    var points=new PointF[samples.Length];
                    for(int i=0;i<samples.Length;i++) points[i]=new PointF(580-(samples.Length-1-i)*9.5f,126-(float)(100*samples[i]/peak));
                    using(var pen=new Pen(Accent,2))g.DrawLines(pen,points);
                    TextRenderer.DrawText(g,Math.Ceiling(peak)+" мс",graph.Font,new Point(10,2),Muted);
                };
                Action render=delegate
                {
                    var q=_controller!=null?_controller.Metrics:_server==null?null:_server.Metrics;
                    title.Text=q==null?"Нет активного соединения":(Current==null?"Основной ПК":Current.Device.Caption)+"    ·    "+q.Describe(System.Diagnostics.Stopwatch.GetTimestamp());
                    samples=q==null?new double[0]:q.Samples();
                    details.Text="Задержка за последние 60 замеров"+(q==null?"":"   ·   "+q.Detail);
                    var options=Current==null?_store.Prefs.Controller:Current.Device.Options;
                    totals.Text="Разрывы   "+options.Disconnects+"      ·      Переподключения   "+options.Reconnects;
                    graph.Invalidate();
                    var entries=_store.Prefs.Events;
                    if(log.Items.Count!=entries.Count || entries.Count>0 && !entries[0].Equals(log.Items[0]))
                    {log.Items.Clear();log.Items.AddRange(entries.ToArray());}
                };
                render();timer.Tick+=delegate{render();};timer.Start();f.ShowDialog(this);
            }
        }
    }
}
