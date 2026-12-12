using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace LanHandoff
{
    public sealed class SavedScreen
    {
        public string Pin;
        public int Source,Destination,Offset,Side,Scale,X,Y,Speed,Number;
        public bool Free,Restore;
    }

    public sealed class WorkspaceProfile
    {
        public List<SavedScreen> Screens=new List<SavedScreen>();
        public bool Pause,Full,Match;
        public int Delay,Corner,Modifier;
    }

    internal sealed partial class MainForm
    {
        private void SpacesDialog()
        {
            using(var f=Dialog("Профили рабочего пространства",530,360))
            {
                var profiles=_store.Prefs.Spaces;
                var names=new ComboBox {Left=22,Top=76,Width=484,BackColor=InputFill,ForeColor=Ink,MaxLength=48};
                Caption(f,"Рабочее пространство",15,Ink,true).SetBounds(20,18,470,42);
                f.Controls.Add(names);
                foreach(string key in profiles.Keys) names.Items.Add(key);
                if(names.Items.Count>0) names.SelectedIndex=0;
                else names.Text="Дом";
                Caption(f,"Схема сохранённых ПК, скорость, переходы и игровой режим.\nПрава доступа остаются прежними.",10,Muted).SetBounds(22,118,480,65);
                var json=new JavaScriptSerializer();
                Command(f,"Сохранить",null,delegate
                {
                    string name=names.Text.Trim();
                    if(name=="" || (!profiles.ContainsKey(name) && profiles.Count>=20)){MessageBox.Show(f,"Введите имя. Лимит — 20 профилей."); return;}
                    if(profiles.ContainsKey(name) && !Ask("Заменить профиль «"+name+"»?")) return;
                    var p=_store.Prefs;
                    var group=new WorkspaceProfile {Pause=_game.Checked,Full=_fullGuard.Checked,Match=_store.MatchPointer,
                        Delay=p.Delay,Corner=p.Corner,Modifier=p.Modifier};
                    foreach(Device d in _store.Devices)
                    {
                        var l=d.Layout;
                        group.Screens.Add(new SavedScreen {Pin=d.Pin,Source=l.Source,Destination=l.Destination,Offset=l.Offset,
                            Scale=l.Scale,X=l.X,Y=l.Y,Side=(int)d.Side,Free=l.Free,Number=d.Options.Number,Speed=d.Options.Speed,Restore=d.Options.Restore});
                    }
                    profiles[name]=json.Serialize(group); SavePreferences(); f.Close();
                }).SetBounds(22,206,155,42);
                Command(f,"Применить",null,delegate
                {
                    string value;
                    if(!profiles.TryGetValue(names.Text.Trim(),out value)) return;
                    if(_joining!=null || _connecting || _server!=null)
                    { MessageBox.Show(f,"Дождитесь подключения или остановите приём."); return; }
                    var group=json.Deserialize<WorkspaceProfile>(value);
                    var departing=new List<LinkedScreen>();
                    for(int i=0;i<4;i++)
                    {
                        var peer=_screens[i];
                        if(peer!=null && !group.Screens.Exists(x=>x.Pin==peer.Device.Pin && x.Restore)) departing.Add(peer);
                    }
                    if(departing.Exists(peer=>peer.Client.Transfers!=null && peer.Client.Transfers.Files.Active!=null))
                    { MessageBox.Show(f,"Дождитесь завершения передач на отключаемых ПК."); return; }
                    if(departing.Count>0 && !Ask("При смене профиля отключатся ПК вне группы. Продолжить?")) return;
                    _clipboardCheck.Checked=false;
                    foreach(var peer in departing) RemoveScreen(peer.Client,"Смена профиля",false);
                    _pausedPeers.Clear();
                    foreach(var device in _store.Devices) device.Options.Restore=false;
                    var p=_store.Prefs;
                    p.Delay=group.Delay;p.Corner=group.Corner;p.Modifier=group.Modifier;
                    _store.MatchPointer=group.Match;
                    _game.Checked=group.Pause;_fullGuard.Checked=group.Full;
                    if(_hooks!=null) _hooks.DeactivateRemote();
                    _map.BeginMotion();
                    foreach(var item in group.Screens)
                    {
                        var d=_store.Devices.Find(x=>x.Pin==item.Pin);
                        if(d==null) continue;
                        d.Options.Number=item.Number; d.Options.Speed=item.Speed; d.Options.Restore=item.Restore;
                        d.Side=(PeerPlacement)item.Side;
                        d.Layout=new Placement {Source=item.Source,Destination=item.Destination,Scale=item.Scale,
                            Offset=item.Offset,X=item.X,Y=item.Y,Free=item.Free};
                        for(int i=0;i<4;i++) if(_screens[i]!=null && _screens[i].Device==d) _screens.Move(_screens[i],d.Side);
                    }
                    var used=new HashSet<int>();
                    for(int i=0;i<4;i++)
                    {
                        var peer=_screens[i]; if(peer==null) continue;
                        int desired=peer.Device.Options.Number;
                        peer.Number=desired>=2 && desired<=5 && used.Add(desired)?desired:0;
                    }
                    for(int i=0;i<4;i++)
                    {
                        var peer=_screens[i]; if(peer==null || peer.Number!=0) continue;
                        int next=2;
                        while(!used.Add(next)) next++;
                        peer.Device.Options.Number=peer.Number=next;
                    }
                    if(Current!=null) { _draft=Current.Device.Layout.Copy(); _draftSide=Current.Side; }
                    else SelectDevice(_store.Devices.Find(x=>x.Options.Restore));
                    _map.Invalidate(); _retry=_store.Automatic; _next=DateTime.MinValue;
                    SavePreferences(); f.Close();
                }).SetBounds(187,206,152,42);
                Command(f,"Удалить",null,delegate
                {
                    if(profiles.ContainsKey(names.Text.Trim()) && Ask("Удалить выбранный профиль?"))
                    {profiles.Remove(names.Text.Trim()); SavePreferences(); f.Close();}
                }).SetBounds(350,206,155,42);
                Command(f,"Обои этого ПК",null,delegate
                {
                    _store.Prefs.Wallpaper=PickWallpaper(f,_store.Prefs.Wallpaper); SavePreferences(); _map.Invalidate();
                }).SetBounds(22,280,208,40);
                Command(f,"Сбросить обои",null,delegate
                {
                    _store.Prefs.Wallpaper=""; SavePreferences(); _map.Invalidate();
                }).SetBounds(250,280,210,40);
                f.ShowDialog(this);
            }
        }

        internal static byte[] MagicPacket(string address)
        {
            var mac=System.Net.NetworkInformation.PhysicalAddress.Parse(address.Trim().Replace(":","").Replace("-","").ToUpperInvariant()).GetAddressBytes();
            if(mac.Length!=6) throw new FormatException("Укажите MAC-адрес из шести байтов.");
            var packet=new byte[102];
            for(int i=0;i<6;i++) packet[i]=255;
            for(int i=0;i<16;i++) Buffer.BlockCopy(mac,0,packet,6+i*6,6);
            return packet;
        }

        private void DevicesDialog()
        {
            using(var f=Dialog("Устройства и доступ",548,592))
            {
                var peers=new ComboBox {Left=22,Top=24,Width=500,DropDownStyle=ComboBoxStyle.DropDownList,BackColor=InputFill,ForeColor=Ink};
                peers.Items.Add("Входящее управление · этот ПК");
                foreach(var device in _store.Devices) peers.Items.Add(device);
                f.Controls.Add(peers);
                var name=new TextBox {Left=218,Top=79,Width=304,MaxLength=42,BackColor=InputFill,ForeColor=Ink};
                var mac=new TextBox {Left=218,Top=119,Width=304,MaxLength=17,BackColor=InputFill,ForeColor=Ink};
                Caption(f,"Имя компьютера",10,Muted).SetBounds(22,73,190,34);
                Caption(f,"MAC для Wake-on-LAN",10,Muted).SetBounds(22,113,190,34);
                f.Controls.AddRange(new Control[]{name,mac});
                var speed=Number(f,"Скорость мыши, %",157,25,300,100);
                speed.Left=340;
                var toggles=new List<Switch>();
                foreach(var text in new[]{"Мышь","Клавиатура","Буфер обмена и изображения","Файлы и папки","Восстанавливать в группе"})
                {
                    var toggle=Add(f,new Switch(text));
                    toggle.SetBounds(22,210+toggles.Count*37,500,32);toggles.Add(toggle);
                }
                string picture="";
                var wallpaper=Command(f,"Обои…",null,delegate {picture=PickWallpaper(f,picture);});
                wallpaper.SetBounds(22,410,115,38);
                var reset=Command(f,"Убрать",null,delegate {picture="";});
                reset.SetBounds(144,410,106,38);
                var wake=Command(f,"Разбудить по сети",null,delegate
                {
                    try
                    {
                        byte[] packet=MagicPacket(mac.Text);
                        using(var udp=new UdpClient()) {udp.EnableBroadcast=true; udp.Ttl=1; udp.Send(packet,packet.Length,new IPEndPoint(IPAddress.Broadcast,9));}
                        MessageBox.Show(f,"Пакет отправлен. Для включения ПК нужна поддержка Wake-on-LAN.");
                    }
                    catch(Exception ex){MessageBox.Show(f,ex.Message);}
                });
                wake.SetBounds(264,410,258,38);
                var hint=Caption(f,"",9,Muted);
                hint.SetBounds(22,452,500,51);
                var revoke=Command(f,"Отозвать доступ",null,delegate
                {
                    var device=peers.SelectedItem as Device;
                    if(!Ask(device==null?"Остановить приём и отозвать доступ основного ПК?":"Отключить этот ПК и удалить сохранённую пару здесь?"))return;
                    if(device==null)
                    {
                        if(_server!=null) StartTargetClicked(null,EventArgs.Empty);
                        _store.RevokeController();
                    }
                    else
                    {
                        for(int i=0;i<4;i++) if(_screens[i]!=null && _screens[i].Device==device)
                            RemoveScreen(_screens[i].Client,"Пара удалена",false);
                        device.Options.Resume.Clear(true);
                        _store.Devices.Remove(device);
                        if(_store.Preferred==device.Pin) _store.Preferred="";
                    }
                    SavePreferences(); f.Close();
                });
                revoke.SetBounds(22,522,190,42);
                peers.SelectedIndexChanged+=delegate
                {
                    var device=peers.SelectedItem as Device;
                    var o=device==null?_store.Prefs.Controller:device.Options;
                    name.Text=o.Name;mac.Text=o.Mac;speed.Value=o.Speed;picture=o.Wallpaper;
                    name.Enabled=mac.Enabled=speed.Enabled=wallpaper.Enabled=reset.Enabled=wake.Enabled=toggles[4].Enabled=device!=null;
                    toggles[0].Checked=o.Mouse;toggles[1].Checked=o.Keyboard;
                    toggles[2].Checked=o.Clipboard;toggles[3].Checked=o.Files;toggles[4].Checked=o.Restore;
                    revoke.Enabled=device!=null || _store.HasController || _server!=null;
                    hint.Text=device==null?"Правила приёма действуют на этом ПК. Отзыв закрывает сеанс и аннулирует сохранённый ключ.":"Для полного отзыва доверия удалите пару и на принимающем ПК.";
                };
                peers.SelectedIndex=Current==null?0:Math.Max(0,peers.Items.IndexOf(Current.Device));
                var ok=Command(f,"Сохранить",null,delegate
                {
                    var d=peers.SelectedItem as Device;
                    var o=d==null?_store.Prefs.Controller:d.Options;
                    if(mac.Text!="") try{MagicPacket(mac.Text);}catch(FormatException ex){MessageBox.Show(f,ex.Message);return;}
                    if(_hooks!=null) _hooks.DeactivateRemote();
                    o.Name=name.Text.Trim();o.Mac=mac.Text;o.Speed=(int)speed.Value;o.Wallpaper=picture;
                    o.Mouse=toggles[0].Checked;o.Keyboard=toggles[1].Checked;
                    o.Clipboard=toggles[2].Checked;o.Files=toggles[3].Checked;o.Restore=toggles[4].Checked;
                    if(!o.Clipboard) _clipboardCheck.Checked=false;

                    if(d!=null && o.Restore) { _pausedPeers.Remove(d); _retry=_store.Automatic; }
                    foreach(var transfer in AllTransfers())
                        if(transfer!=null && transfer.Access==o && !o.Files)
                        {
                            transfer.Files.Cancel();
                            var partial=o.Resume.Peek;
                            if(partial!=null) transfer.Files.Discard(partial);
                        }
                    if(!o.Files) o.Resume.Clear();
                    if(d==null && _server!=null) _server.ResetInput();
                    SavePreferences(); _map.Invalidate(); f.Close();
                });
                ok.Primary=true;ok.SetBounds(350,522,172,42);
                f.ShowDialog(this);
            }
        }
    }
}
