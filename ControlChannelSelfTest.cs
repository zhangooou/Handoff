using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed partial class MainForm
    {
        // Run the actual window and menu callbacks without loading a profile, creating
        // a notification icon, starting discovery or installing keyboard/mouse hooks.
        internal static void TestTrayAndMenus()
        {
            using (var form = new MainForm { StartPosition = FormStartPosition.Manual,
                Location = new Point(-30000, -30000), Opacity = 0, ShowInTaskbar = false })
            using (var tray = form.CreateTrayMenu())
            {
                form.Show();
                Application.DoEvents();
                IntPtr original = form.Handle;
                int recreations = 0;
                form.HandleDestroyed += delegate { recreations++; };
                for (int i = 0; i < 12; i++)
                {
                    if (i % 3 == 0) form.Close();
                    else
                    {
                        var minimize = Message.Create(form.Handle, 0x0112, new IntPtr(0xF020), IntPtr.Zero);
                        form.WndProc(ref minimize);
                    }
                    if (i % 3 != 2)
                    {
                        Application.DoEvents();
                        if (form.Visible || form.IsDisposed)
                            throw new InvalidOperationException("hide to tray, step " + i + ", state=" + form.WindowState);
                    }
                    if (i % 3 == 2) form.ShowFromTray(); // Immediate restore, as with a double click.
                    else tray.Items[0].PerformClick();
                    Application.DoEvents();
                    if (!form.Visible || form.WindowState != FormWindowState.Normal ||
                        recreations != 0 || form.Handle != original)
                        throw new InvalidOperationException("restore from tray, step " + i +
                            ", state=" + form.WindowState + ", handles replaced=" + recreations);

                    using (var menu = form.NewPopupMenu())
                    {
                        menu.Opacity = 0;
                        menu.Items.Add("Test");
                        menu.Show(form, 0, 0);
                        menu.Close(i % 2 == 0 ? ToolStripDropDownCloseReason.AppClicked :
                            ToolStripDropDownCloseReason.Keyboard);
                        if (menu.IsDisposed) throw new InvalidOperationException("popup disposed inside Closed");
                        Application.DoEvents();
                        if (!menu.IsDisposed) throw new InvalidOperationException("popup was not released");
                    }
                }
                form.WindowState = FormWindowState.Maximized;
                Application.DoEvents();
                form.WindowState = FormWindowState.Minimized;
                Application.DoEvents();
                tray.Items[0].PerformClick();
                Application.DoEvents();
                if (!form.Visible || form.WindowState != FormWindowState.Maximized || recreations != 0)
                    throw new InvalidOperationException("restore maximized window from tray");
            }
        }
    }

    internal static partial class ControlChannelSelfTest
    {
        private static void Check(bool ok, string test)
        {
            if (!ok) throw new InvalidOperationException(test);
        }

        public static bool Run(bool localOnly)
        {
            try
            {
                var motion = new PointerMotion();
                motion.Configure(new Size(1920,1080), new Size(3840,2160), true, 100);
                Check(motion.Convert(3,-2) == new Point(6,-4), "resolution matching");
                motion.Configure(new Size(3840,2160), new Size(1920,1080), true, 100);
                int distance = 0;
                for (int i = 0; i < 100; i++) distance += motion.Convert(-1,0).X;
                Check(distance == -50, "subpixel motion");
                motion.Configure(new Size(1,1), new Size(2,2), false, 100);
                Check(motion.Convert(1,2) == new Point(1,2), "raw motion");
                var quality = new LinkQuality();
                long hz = System.Diagnostics.Stopwatch.Frequency;
                quality.Record(hz, hz + hz/100);
                Check(quality.Describe(hz*2).Contains("10 мс") && quality.Describe(hz*5) == "Нет ответа", "RTT and stale link");
                TestUpdates();
                Check(EdgeGuard.Matches((int)(Keys.Control|Keys.F2),113,Keys.Control) && !EdgeGuard.Matches(113,113,Keys.Control),"shortcut modifiers");
                Check(!EdgeGuard.CanCross(new Rectangle(0,0,200,100),new Point(0,9),0,10),"guarded corner");
                var magic=MainForm.MagicPacket("02:34:56:78:9a:bc");
                Check(magic.Length==102 && magic[5]==255 && magic[6]==2 && magic[101]==188,"wake packet");
                MainForm.TestTrayAndMenus();
                TestAppearanceAndGuard();
                TestStableNumbers();
                TestChangedFile();
                TestManifest();
                TestPackets();
                TestGeometry();
                TestDisplayLayout();
                var boxes = new[] { new Rectangle(0,0,1920,1080),new Rectangle(1920,0,960,540),new Rectangle(1920,540,960,540) };
                int mapped;
                Check(Topology.Neighbor(boxes,0,1,60000,out mapped)==2 && Topology.Neighbor(boxes,1,3,100,out mapped)==2,"shared edge");
                Check(Topology.Snap(new Rectangle(2890,7,960,540),boxes,-1,10)==new Rectangle(2880,0,960,540),"magnet chain");
                var desktop = new Rectangle(-1920, -100, 1920, 1080);
                Check(DesktopDrop.Zone(desktop, 0).Right == desktop.Right &&
                      DesktopDrop.Zone(desktop, 1).Left == desktop.Left &&
                      DesktopDrop.Zone(desktop, 2).Top == desktop.Top &&
                      DesktopDrop.Zone(desktop, 3).Bottom == desktop.Bottom, "drop geometry");
                TestPairing();
                TestClipboard();
                TestAttachments();
                var drag = new DataObject();
                drag.SetData(DataFormats.FileDrop, false, new string[] { "example.txt" });
                Check(DesktopDrop.SingleFile(drag, DragDropEffects.Copy) == "example.txt", "OLE file");
                Check(DesktopDrop.SingleFile(drag, DragDropEffects.Move) == null, "reject move");
                drag.SetData(DataFormats.FileDrop, false, new string[] { "one", "two" });
                Check(DesktopDrop.SingleFile(drag, DragDropEffects.Copy) == null, "reject multiple files");
                if (!localOnly)
                {
                    TestTrust();
                    TestInterruptedTransfer(Environment.GetEnvironmentVariable("LANHANDOFF_LARGE_TEST")=="1");
                    TestGroup();
                    TestExchange();
                    TestSilentPeer();
                }
                return true;
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "LanHandoff-control-self-test.log"), ex.ToString()); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return false;
            }
        }

        private static void TestGroup()
        {
            var group = new ScreenGroup();
            var servers = new TargetServer[4];
            var clients = new ControllerClient[4];
            var deliveries = new int[4];
            var points = new[] { new Point(999, 400), new Point(0, 400), new Point(500, 0), new Point(500, 799) };
            Rectangle bounds = new Rectangle(0, 0, 1000, 800);
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    int index = i;
                    TargetServer server = servers[i] = new TargetServer(delegate { }, text =>
                        Interlocked.Add(ref deliveries[index], text == index.ToString() ? 1 : 100));
                    int port = server.Start(0, true);
                    var client = clients[i] = new ControllerClient(delegate { }, delegate { }, delegate { });
                    client.ConnectAsync("127.0.0.1", port, server.PairingCode, fp => fp == server.Fingerprint).GetAwaiter().GetResult();
                    var screen = new LinkedScreen(client, new Device { Host = "127.0.0.1", Port = port }, (PeerPlacement)i);
                    group.Add(screen);
                    Check(group.Crossing(bounds, points[i], 500, 400) == screen, "route " + i);
                    client.Clipboard.SetLocal(true);
                    server.Clipboard.SetLocal(true);
                }
                Check(group.Count == 4 && group.Crossing(bounds, new Point(501, 400), 500, 400) == null, "four independent edges");
                bool conflict = false;
                try { group.Add(group[0]); } catch (InvalidOperationException) { conflict = true; }
                Check(conflict && group.Count == 4, "occupied edge");
                for (int i = 0; i < 4; i++)
                {
                    ControllerClient client = group.Crossing(bounds, points[i], 500, 400).Client;
                    Check(SpinWait.SpinUntil(() => client.Clipboard != null && client.Clipboard.Enabled, 3000), "group ready");
                    client.SendClipboardText(i.ToString());
                }
                Check(SpinWait.SpinUntil(() => Array.TrueForAll(deliveries, n => n == 1), 3000), "isolated channels");
                servers[0].Stop();
                Check(SpinWait.SpinUntil(() => !clients[0].IsConnected, 3000), "remove one screen");
                var left = group[1];
                var upper = group[2];
                int number = left.Number;
                group.Move(left, PeerPlacement.Above);
                Check(left.Side==upper.Side && group[1]==left && left.Number == number, "multiple screens per side");
                Check(group.ByNumber(number) == left && group.ByNumber(1) == null, "hotkey follows screen after swap");
                group.Move(left, PeerPlacement.Left);
                group.Remove(clients[0]);
                group.Remove(upper.Client);
                group.Add(upper);
                Check(upper.Number==4 && group.ByNumber(4)==upper,"saved shortcut survives out-of-order reconnect");
                Check(group.Count == 3 && group.Crossing(bounds, points[0], 500, 400) == null, "free edge");
                group[2].Client.SendClipboardText("2");
                Check(SpinWait.SpinUntil(() => deliveries[2] == 2, 3000), "other screens still live");
            }
            finally
            {
                foreach (var c in clients) if (c != null) c.Dispose();
                foreach (var s in servers) if (s != null) s.Dispose();
            }
        }

        private static void TestPackets()
        {
            PacketQueue queue = new PacketQueue();
            queue.Add(new InputPacket { Type = WireMessage.MouseMove, A = 4, B = 3 });
            queue.Add(new InputPacket { Type = WireMessage.MouseMove, A = 6, B = -3 });
            queue.Add(new InputPacket { Type = WireMessage.MouseButton, A = 1, Down = true });
            queue.Add(new InputPacket { Type = WireMessage.MouseMove, A = 20 });
            queue.Add(new InputPacket { Type = WireMessage.Key, A = 17, Down = false });
            queue.Add(new InputPacket { Type = WireMessage.MouseMove, B = 8 });
            using (MemoryStream stream = new MemoryStream())
            {
                BinaryWriter writer = new BinaryWriter(stream);
                InputPacket packet;
                while ((packet = queue.Take(0)) != null) SessionChannel.WritePacket(writer, packet);
                stream.Position = 0;
                BinaryReader reader = new BinaryReader(stream);
                Check((WireMessage)reader.ReadByte() == WireMessage.MouseMove && reader.ReadInt32() == 10 &&
                    reader.ReadInt32() == 0, "move before click");
                Check((WireMessage)reader.ReadByte() == WireMessage.MouseButton && reader.ReadInt32() == 1 &&
                    reader.ReadBoolean(), "click");
                Check((WireMessage)reader.ReadByte() == WireMessage.MouseMove && reader.ReadInt32() == 20 &&
                    reader.ReadInt32() == 0, "move after click");
                Check((WireMessage)reader.ReadByte() == WireMessage.Key && reader.ReadInt32() == 17 &&
                    !reader.ReadBoolean(), "release");
                Check((WireMessage)reader.ReadByte() == WireMessage.MouseMove && reader.ReadInt32() == 0 &&
                    reader.ReadInt32() == 8 && stream.Position == stream.Length, "move after key");
            }
            queue.Add(new InputPacket {Type=WireMessage.FileBytes});
            for(int i=0;i<8000;i++) queue.Add(new InputPacket {Type=WireMessage.MouseMove,A=1,B=-1});
            queue.Add(new InputPacket {Type=WireMessage.ReleaseAll});
            var burst=queue.Take(0);
            Check(burst.Type==WireMessage.MouseMove && burst.A==8000 && burst.B==-8000,"high rate pointer burst");
            Check(queue.Take(0).Type==WireMessage.ReleaseAll && queue.Take(0).Type==WireMessage.FileBytes,"input ahead of bulk data");
            queue.Close();
            queue.Add(new InputPacket { Type = WireMessage.Key });
            Check(queue.Take(0) == null, "closed queue");
        }

        private static void TestDisplayLayout()
        {
            var p = new Placement { Scale = 50, Offset = 250 };
            Size full = new Size(1920, 1080);
            Check(p.Place(full, full, PeerPlacement.Right) == new Rectangle(1920,540,960,540), "align bottom");
            Joint seam = p.Seam(full, full, PeerPlacement.Right);
            Check(!seam.Contains(16384) && seam.Contains(49151), "only shared segment is active");
            Check(Math.Abs(seam.Across(49151)-32768)<3, "local offset applied at entry");
            for (int side = 0; side < 4; side++)
                foreach (int scale in new int[] { 25, 75, 100, 200 })
                    foreach (int offset in new int[] { -900, -100, 0, 250, 900 })
                    {
                        p.Scale = scale; p.Offset = offset;
                        var joint = p.Seam(full, new Size(1080,1920), (PeerPlacement)side);
                        Check(joint.First < joint.Last, "overlap must exist");
                        for (int pos = 0; pos <= 65535; pos += 211)
                        {
                            if (!joint.Contains(pos)) continue;
                            int remote = joint.Across(pos);
                            Check(remote >= joint.First && remote <= joint.Last, "valid return segment");
                            Check(Math.Abs(joint.Back(remote)-pos)<=3, "offset roundtrip");
                        }
                    }
            Check(Placement.Index(7,1)==0, "unplugged monitor fallback");
        }

        private static void TestGeometry()
        {
            Rectangle from = new Rectangle(-2560, -420, 2560, 1440);
            Rectangle to = new Rectangle(0, 0, 1920, 1080);
            Point start = new Point(from.Left + 768, from.Top + 432);
            Rectangle[] monitors = { from, to };
            Check(!ScreenEdge.IsExterior(to, 0, new Point(0, 300), monitors), "internal seam");
            Check(ScreenEdge.IsExterior(to, 0, new Point(0, 1050), monitors), "partially exposed edge");
            Check(ScreenEdge.DesktopEntry(to, 0, 0, monitors) == new Point(-2557, 0), "outer entry");
            for (int edge = 0; edge < 4; edge++)
            {
                int position = ScreenEdge.Position(from, edge, start);
                Point entry = ScreenEdge.Entry(to, edge ^ 1, position);
                Check(to.Contains(entry) && (edge < 2 ? entry.Y == 324 : entry.X == 576), "edge transfer");
                Point back = ScreenEdge.Entry(from, edge, ScreenEdge.Position(to, edge ^ 1, entry));
                Check(from.Contains(back) && (edge < 2 ? back.Y == start.Y : back.X == start.X), "return position");
            }
        }

        private static void TestPairing()
        {
            PairingWindow window = new PairingWindow();
            Check(window.IsOpen(299) && !window.IsOpen(300), "expiry");
            string code = window.Code;
            Check(!PairingWindow.ValidCode("12345a") && window.Accept(code) && !window.Accept(code), "one time use");
            window = new PairingWindow();
            string wrong = window.Code == "000000" ? "111111" : "000000";
            for (int i = 0; i < 5; i++) Check(!window.Accept(wrong), "wrong code");
            Check(window.Code == null, "attempt limit");
        }

        private static void TestClipboard()
        {
            ClipboardSession session = new ClipboardSession(delegate { });
            session.SetLocal(true);
            Check(!session.Enabled, "single-sided clipboard consent");
            session.SetPeer(true);
            session.MarkHandled(42);
            Check(!session.HasChange(42) && session.HasChange(43), "no initial send");
            session.MarkHandled(43);
            Check(!session.HasChange(43), "no echo");
            session.SetPeer(false);
            Check(!session.HasChange(44), "clipboard consent revoked");
            string text = new string('ы', WireProtocol.MaxClipboardBytes / 2);
            using (MemoryStream stream = new MemoryStream())
            {
                BinaryWriter writer = new BinaryWriter(stream);
                WireProtocol.WriteClipboardText(writer, text);
                stream.Position = 0;
                Check(WireProtocol.ReadClipboardText(new BinaryReader(stream)) == text, "512 KiB roundtrip");
                try { WireProtocol.WriteClipboardText(writer, text + "a"); }
                catch (InvalidDataException) { return; }
                throw new InvalidOperationException("oversized clipboard");
            }
        }

        private static void TestAttachments()
        {
            using (Bitmap original = new Bitmap(17, 8))
            {
                original.SetPixel(14, 7, Color.Teal);
                Attachment a = Attachment.FromImage(original);
                using (Bitmap restored = a.ToBitmap())
                    Check(restored.GetPixel(14, 7).ToArgb() == Color.Teal.ToArgb(), "pixel roundtrip");
            }
            foreach (Attachment invalid in new[] {
                new Attachment { Name = "../outside" },
                new Attachment { Name = "huge", Size = Attachment.Limit + 1 },
                new Attachment { Name = "invalid", Width = 100, Height = 100, Size = 1 } })
            {
                bool rejected = false;
                try { invalid.Validate(); } catch (InvalidDataException) { rejected = true; }
                Check(rejected, "invalid attachment");
            }
        }

        private static void TestTransfer(Transfers source, Transfers destination)
        {
            byte[] bytes = new byte[149123];
            new Random(5).NextBytes(bytes);
            var file = new Attachment { Name = "пример.bin", Data = bytes, Size = bytes.Length };
            using (var receipt = new ManualResetEventSlim())
            {
                bool received = false;
                bool? accepted = null;
                source.Finished = (a, ok) => { if (a == file) accepted = ok; receipt.Set(); };
                destination.Received = a =>
                {
                    received = a.Name == file.Name && System.Linq.Enumerable.SequenceEqual(a.Data, bytes);
                    destination.Complete(a, received);
                };
                destination.Offer = a => destination.Decide(a, false);
                source.Start(file);
                Check(receipt.Wait(3000) && !received && accepted == false, "declined file");
                receipt.Reset();
                destination.Offer = a => destination.Decide(a, true);
                source.Start(file);
                Check(receipt.Wait(3000) && received && accepted == true, "multi-block TLS file");
            }
        }

        private static void TestUpdates()
        {
            string json = @"{""tag_name"":""v99.1.0"",""draft"":false,""prerelease"":false,""assets"":[
                {""name"":""LanHandoff.exe"",""digest"":""sha256:HASH"",""size"":10000},
                {""name"":""LanHandoff.exe.sig"",""size"":256}]}".Replace("HASH", new string('a', 64));
            Func<string, Updates.Release> parse = s => Updates.Parse(System.Text.Encoding.UTF8.GetBytes(s));
            Check(parse(json).Binary != null && parse(json.Replace("v99", "v1")) == null, "only newer stable releases");
            Check(parse(json.Replace("false", "true")) == null && parse(json.Replace("v99", "../v99")) == null, "invalid release");
            Check(parse(json.Replace("sha256", "md5")).Binary == null && parse(json.Replace(".sig", ".txt")).Binary == null, "missing verification data");
            byte[] data = File.ReadAllBytes(Application.ExecutablePath);
            using (var rsa = RSA.Create(2048))
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                string digest = "sha256:" + BitConverter.ToString(hash).Replace("-", "");
                var signature = rsa.SignHash(hash, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                Check(Updates.Verified(data, signature, digest, rsa), "valid signature");
                Check(!Updates.Verified(data, signature, digest + "0", rsa), "invalid digest");
                signature[0] ^= 1;
                Check(!Updates.Verified(data, signature, digest, rsa), "invalid signature");
            }
            string root = Path.Combine(Path.GetTempPath(), "LanHandoff-update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string path = Path.Combine(root, "test.exe");
                File.WriteAllText(path, "old");
                bool rejected = false;
                try { Updates.Install(path, data, new Version(99, 1, 0, 0)); }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected && File.ReadAllText(path) == "old", "version mismatch preserves original");
                Updates.Install(path, data, Updates.Current);
                Check(File.ReadAllText(Directory.GetFiles(root, "*.bak")[0]) == "old" &&
                    System.Linq.Enumerable.SequenceEqual(data, File.ReadAllBytes(path)), "replace with backup");
            }
            finally { Directory.Delete(root, true); }
        }

        private static void TestTrust()
        {
            IPAddress ip = IPAddress.Parse("192.168.1.12");
            Check(LocalDiscovery.Parse(ip, System.Text.Encoding.ASCII.GetBytes("LanHandoff/3 24800")).Port == 24800, "discovery");
            Check(LocalDiscovery.Parse(ip, new byte[1024]) == null, "reject invalid beacon");
            string root = Path.Combine(Path.GetTempPath(), "LanHandoff-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                DeviceStore store = new DeviceStore(root);
                using (var receiver = new TargetServer(delegate { }, delegate { }))
                using (var client = new ControllerClient(delegate { }, delegate { }, delegate { }))
                {
                    int port = receiver.Start(0, true, store);
                    client.ConnectAsync("127.0.0.1", port, receiver.PairingCode, fp => fp == receiver.Fingerprint, true).GetAwaiter().GetResult();
                    Check(client.Paired != null && receiver.TrustedOnly && store.HasController, "saved pair");
                    client.Paired.Layout = new Placement { Source = 1, Destination = 2, Offset = -145, Scale = 125 };
                    for (int i=0; i<50; i++) store.History.Add(new TransferRecord { Name="old", Peer="test" });
                    store.Record(TransferRecord.Create(new Attachment { Name="test.bin", Size=123 }, "PC", true, true));
                    store.AutoUpdate=true; store.Light=true; store.AccentIndex=3;
                    store.Games.Add(new GameProfile { Name = "sample.exe", Pause = false, Speed = 125 });
                    client.Paired.Options.Restore=true;
                    client.Paired.Options.Keyboard=false;
                    client.Paired.Options.Speed=145;
                    store.Prefs.Delay=250;
                    store.Prefs.Spaces["Дом"]="{}";
                    store.Prefs.Events.Add("event");
                    client.Paired.Layout.Free=true;
                    client.Paired.Layout.X=-1234;
                    store.Remember(client.Paired);
                }
                store = new DeviceStore(root);
                Check(store.History.Count == 50 && store.History[0].Name == "test.bin" && store.History[0].Success &&
                    store.History[0].Sending && store.History[0].Size == 123, "bounded history");
                store.History.Clear();
                store.KeepHistory = false;
                store.Record(new TransferRecord());
                store.Save();
                var cleared = new DeviceStore(root);
                Check(!cleared.KeepHistory && cleared.History.Count == 0, "history cleared and disabled");
                Check(store.AutoUpdate && store.Light && store.AccentIndex==3, "palette persistence");
                Check(GameProfile.Find(store.Games, "Sample.EXE").Speed == 125 && !store.Games[0].Pause, "game profile persisted");
                Device device = store.Devices[0];
                Check(!device.Options.Keyboard && device.Options.Speed==145 && store.Prefs.Delay==250 &&
                    store.Prefs.Spaces.ContainsKey("Дом") && store.Prefs.Events.Count==1,"device and workspace persistence");
                Check(device.Options.Restore && device.Layout.Free && device.Layout.X==-1234,"group restore");
                Check(LocalDiscovery.Parse(ip, System.Text.Encoding.ASCII.GetBytes("LanHandoff/3 24800|"+device.Pin)).Pin==device.Pin,"address hint");
                Check(device.Layout.Source == 1 && device.Layout.Destination == 2 &&
                    device.Layout.Offset == -145 && device.Layout.Scale == 125, "profile layout persisted");
                byte[] nonce = DeviceStore.RandomBytes();
                Check(!store.Verify(DeviceStore.RandomBytes(), DeviceStore.Proof(device.Secret, nonce)), "reject replay");
                using (var receiver = new TargetServer(delegate { }, delegate { }))
                using (var client = new ControllerClient(delegate { }, delegate { }, delegate { }))
                {
                    receiver.Access=store.Prefs.Controller;
                    int port = receiver.Start(0, true, store);
                    Check(receiver.TrustedOnly && receiver.PairingCode == null, "no PIN fallback");
                    client.ConnectAsync("127.0.0.1", port, null, fp => false, true, device).GetAwaiter().GetResult();
                    Check(client.IsConnected && receiver.IsClientConnected, "trusted reconnect after restart");
                    Check(client.Displays[0] == Placement.Monitors()[0].Size, "monitor metadata");
                    int badge = -1;
                    receiver.Identify = (index, id) => Interlocked.Exchange(ref badge, index == 0 ? id : -1);
                    client.Enqueue(new InputPacket { Type = WireMessage.Identify, A = 0, B = 3 });
                    Check(SpinWait.SpinUntil(() => badge == 3, 2000), "identify display over TLS");
                    var sink=receiver.Transfers.Files;
                    string output=Path.Combine(root,"received.bin");
                    sink.Offer=j=>{sink.Accept(j,output);sink.Toggle();};
                    client.Transfers.Files.Start(FileJob.Create(new[]{Application.ExecutablePath}));
                    Check(SpinWait.SpinUntil(()=>sink.Active!=null && sink.Active.Done>0,5000),"transfer before revocation");
                    receiver.Stop();
                    store.RevokeController();
                    Check(SpinWait.SpinUntil(()=>!client.IsConnected,3000),"revoke stops active session");
                    Check(sink.Checkpoints.Peek==null && !File.Exists(output) && Directory.GetFiles(root,"*.part").Length==0,
                        "revoke removes partial transfer");
                }
                Check(!new DeviceStore(root).HasController && new DeviceStore(root).Devices.Count==1 &&
                    !store.Verify(nonce,DeviceStore.Proof(device.Secret,nonce)),"independent revoke");
                store.Forget();
                Check(!new DeviceStore(root).HasController && !store.Verify(nonce, DeviceStore.Proof(device.Secret, nonce)), "revoke trust");
            }
            finally
            {
                File.Delete(Path.Combine(root, "devices-v3.bin"));
                if (Directory.Exists(root)) Directory.Delete(root);
            }
        }

        private static void TestExchange()
        {
            using (ManualResetEventSlim sent = new ManualResetEventSlim())
            using (ManualResetEventSlim reply = new ManualResetEventSlim())
            using (ManualResetEventSlim lost = new ManualResetEventSlim())
            using (TargetServer server = new TargetServer(delegate { }, text => { if (text == "Привет") sent.Set(); }))
            {
                int port = server.Start(0, true);
                string code = server.PairingCode;
                using (ControllerClient rejected = new ControllerClient(delegate { }, delegate { }, delegate { }))
                {
                    bool refused = false;
                    try { rejected.ConnectAsync("127.0.0.1", port, code, fp => false).GetAwaiter().GetResult(); }
                    catch (System.Security.Authentication.AuthenticationException) { refused = true; }
                    Check(refused && !server.IsClientConnected && code == server.PairingCode, "certificate refusal");
                }
                using (ControllerClient client = new ControllerClient(delegate { },
                    text => { if (text == "reply") reply.Set(); }, delegate { lost.Set(); }))
                {
                    client.ConnectAsync("127.0.0.1", port, code, fp => fp == server.Fingerprint).GetAwaiter().GetResult();
                    Check(server.PairingCode == null && server.IsClientConnected, "authenticated");
                    Check(!lost.Wait(SessionChannel.TimeoutMs + 500), "idle heartbeat");
                    Check(server.Quality.Contains("мс") && client.Quality.Contains("мс"), "TLS ping and pong");
                    client.Clipboard.SetLocal(true);
                    client.SendClipboardText("Привет");
                    Check(!sent.Wait(200), "clipboard disabled at peer");
                    server.Clipboard.SetLocal(true);
                    Check(SpinWait.SpinUntil(() => client.Clipboard.Enabled && server.Clipboard.Enabled, 3000), "mutual consent");
                    client.SendClipboardText("Привет");
                    Check(sent.Wait(3000), "controller to target");
                    server.SendClipboardText("reply", server.Clipboard);
                    Check(reply.Wait(3000), "target to controller");
                    TestTransfer(client.Transfers, server.Transfers);
                    TestTransfer(server.Transfers, client.Transfers);
                    TestFiles(client.Transfers.Files,server.Transfers.Files);
                    TestConsentChange(client.Transfers,server.Transfers);
                    server.Access.Clipboard=false;
                    sent.Reset();
                    client.SendClipboardText("Привет");
                    Check(!sent.Wait(200),"receiving ACL");
                    TestDenied(client.Transfers,server.Transfers);
                    client.Dispose();
                    Check(SpinWait.SpinUntil(() => server.PairingCode != null, 3000), "fresh pairing window");
                }
                using (ControllerClient next = new ControllerClient(delegate { }, delegate { }, delegate { lost.Set(); }))
                {
                    next.ConnectAsync("127.0.0.1", port, server.PairingCode, fp => fp == server.Fingerprint).GetAwaiter().GetResult();
                    Check(!next.Clipboard.Enabled && !server.Clipboard.Enabled, "fresh clipboard state");
                    server.Stop();
                    Check(lost.Wait(3000) && !next.IsConnected, "disconnect callback");
                }
            }
        }

        private static void TestConsentChange(Transfers sender, Transfers receiver)
        {
            int result=0, delivered=0;
            receiver.Received=a=>{Interlocked.Increment(ref delivered);receiver.Complete(a,true);};
            sender.Finished=(a,ok)=>Interlocked.Exchange(ref result,ok?1:-1);
            foreach(bool revokeSender in new[]{true,false})
            {
                result=0;
                receiver.Offer=a=>
                {
                    a.Consent=receiver.Clipboard.Consent;
                    var session=revokeSender?sender.Clipboard:receiver.Clipboard;
                    session.SetLocal(false);
                    session.SetLocal(true);
                    receiver.Decide(a,true);
                };
                Check(SpinWait.SpinUntil(()=>sender.Clipboard.Enabled && receiver.Clipboard.Enabled,3000),"clipboard enabled");
                sender.Start(new Attachment {Name="image",Width=128,Height=128,Size=65536,Data=new byte[65536],
                    Consent=sender.Clipboard.Consent});
                Check(SpinWait.SpinUntil(()=>result!=0,3000) && result==-1 && delivered==0,"stale image cancelled");
            }
            result=0;
            receiver.Offer=a=>receiver.Decide(a,true);
            sender.Start(new Attachment {Name="rtf",Format=1,Size=8,Data=new byte[8]});
            Check(SpinWait.SpinUntil(()=>result==1,3000) && delivered==1,"next manual transfer");
        }

        private static void TestDenied(Transfers sender,Transfers receiver)
        {
            bool offered=false;
            int accepted=0;
            receiver.Offer=a=>{offered=true;receiver.Decide(a,false);};
            sender.Finished=(a,ok)=>Interlocked.Exchange(ref accepted,ok?1:-1);
            sender.Start(new Attachment {Format=1,Name="rtf",Size=8,Data=new byte[8]});
            Check(SpinWait.SpinUntil(()=>accepted==-1,3000) && !offered,"deny rich clipboard before offer");
            receiver.Access.Files=false;
            receiver.Files.Offer=j=>{offered=true;receiver.Files.Cancel();};
            sender.Files.Finished=(j,ok,msg)=>Interlocked.Exchange(ref accepted,ok?1:-1);
            accepted=0;
            sender.Files.Start(FileJob.Create(new[]{Application.ExecutablePath}));
            Check(SpinWait.SpinUntil(()=>accepted==-1,3000) && !offered,"deny file transfer before offer");
        }

        private static void TestAppearanceAndGuard()
        {
            var screen = new Rectangle(-1920, -60, 1920, 1080);
            Check(GameGuard.IsFullscreen(screen, screen, "Borderless"), "fullscreen on secondary monitor");
            Check(!GameGuard.IsFullscreen(screen, new Rectangle(-1920,-30,1920,1050), "Maximized") &&
                !GameGuard.IsFullscreen(screen, new Rectangle(0,0,1920,1080), "Other") &&
                !GameGuard.IsFullscreen(screen, screen, "WorkerW"), "desktop and windowed guard");
            foreach (bool light in new[] {true, false})
            {
                var panel = Color.FromArgb(light ? -1 : unchecked((int)0xff161c27));
                var canvas = light ? Color.FromArgb(240,244,249) : Color.FromArgb(13,17,25);
                var ink = light ? Color.FromArgb(24,36,56) : Color.FromArgb(242,245,250);
                foreach (Color raw in new[] {Color.Black, Color.White, Color.Gray, Color.Yellow, Color.Blue, panel, canvas, ink})
                {
                    var c = MainForm.ReadableAccent(raw, panel, canvas, ink, light ? 12 : 15);
                    Check(MainForm.Contrast(c, canvas) >= 4.5 && MainForm.Contrast(c, panel) >= 4.5 &&
                        MainForm.Contrast(MainForm.ButtonText(c), c) >= 4.5, "accent contrast");
                }
            }
        }

        private static void TestStableNumbers()
        {
            var devices=new System.Collections.Generic.List<Device>();
            for(int i=0;i<3;i++)
                devices.Add(new Device {Host="127.0.0.1",Port=25000+i,Pin="pin"+i,Options=new DeviceOptions {Restore=true,Number=i+2}});
            var group=new ScreenGroup();
            using(var a=new ControllerClient(delegate{},delegate{},delegate{}))
            using(var b=new ControllerClient(delegate{},delegate{},delegate{}))
            using(var c=new ControllerClient(delegate{},delegate{},delegate{}))
            {
                devices[2].Options.Number=0;
                group.Add(new LinkedScreen(c,devices[2],PeerPlacement.Right),devices);
                group.Add(new LinkedScreen(b,devices[1],PeerPlacement.Left),devices);
                group.Add(new LinkedScreen(a,devices[0],PeerPlacement.Right),devices);
                Check(group.ByNumber(2).Client==a && group.ByNumber(3).Client==b && group.ByNumber(4).Client==c,"reserve offline member numbers");
                group.Remove(b);
                group.Add(new LinkedScreen(b,devices[1],PeerPlacement.Above),devices);
                Check(group.ByNumber(3).Client==b,"manual reconnect");
                var o=devices[1].Options;
                o.Connected(); o.Lost(); o.Connected(); o.Connected();
                Check(o.Disconnects==1 && o.Reconnects==1 && !o.Interrupted,"reconnect counters");
            }
        }

        private static void TestManifest()
        {
            foreach(var bad in new[] { @"..\escape", @"C:\file", @"\\network\share", @"dir\foo:bar", @"dir\CON.txt", "a/../b", @"parent\..\file" })
            {
                using(var ms=new MemoryStream())
                {
                    var w=new BinaryWriter(ms);
                    w.Write(false);w.Write(-1);w.Write(0);w.Write(0);w.Write(1);
                    var name=System.Text.Encoding.UTF8.GetBytes(bad);
                    w.Write(name.Length);w.Write(name);w.Write(0L);ms.Position=0;
                    bool blocked=false;
                    try{FileJob.Read(Guid.NewGuid(),new BinaryReader(ms));}
                    catch(InvalidDataException){blocked=true;}
                    Check(blocked,"unsafe path rejected");
                }
            }
            var q=new LinkQuality();
            long hz=System.Diagnostics.Stopwatch.Frequency;
            for(int i=1;i<=75;i++) q.Record(i*hz,i*hz+hz/100);
            Check(q.Samples().Length==60,"latency history bound");
        }

        private static void TestFiles(FilePipe source,FilePipe sink)
        {
            string root=Path.Combine(Path.GetTempPath(),"Handoff-files-"+Guid.NewGuid().ToString("N"));
            string photo=Path.Combine(root,"big.bin"), folder=Path.Combine(root,"папка"), result=Path.Combine(root,"result");
            Directory.CreateDirectory(folder);
            try
            {
                using(var file=File.Create(photo)) {file.SetLength(35*1024*1024);file.Position=file.Length-1;file.WriteByte(123);}
                File.WriteAllText(Path.Combine(folder,"notes.txt"),"sample");
                File.WriteAllBytes(Path.Combine(folder,"empty"),new byte[0]);
                int complete=0;
                sink.Offer=j=>{sink.Accept(j,result);sink.Toggle();};
                source.Finished=(j,ok,detail)=>Interlocked.Exchange(ref complete,ok?1:-1);
                source.Start(FileJob.Create(new[]{photo,folder}));
                Check(SpinWait.SpinUntil(()=>sink.Active!=null && sink.Active.Done>0,4000),"stream accepted");
                Check(!Directory.Exists(result) && sink.Active.Paused,"staged and paused");
                sink.Toggle();
                Check(SpinWait.SpinUntil(()=>complete!=0,13000) && complete==1,"resume and complete");
                using(var file=File.OpenRead(Path.Combine(result,"big.bin")))
                {
                    file.Position=file.Length-1;
                    Check(file.Length==35*1024*1024 && file.ReadByte()==123,"large file streamed");
                }
                Check(File.ReadAllText(Path.Combine(result,"папка","notes.txt"))=="sample" &&
                    File.Exists(Path.Combine(result,"папка","empty")),"folder and empty file");
                complete=0;
                sink.Offer=j=>{sink.Accept(j,result+".cancel");sink.Cancel();};
                source.Start(FileJob.Create(new[]{photo}));
                Check(SpinWait.SpinUntil(()=>complete==-1,3000) && !File.Exists(result+".cancel") &&
                    Directory.GetFiles(root,"*.part").Length==0,"cancel cleanup");
                sink.Offer=null; source.Finished=null;
            }
            finally { Directory.Delete(root,true); }
        }

        private static void TestSilentPeer()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                using (TcpClient client = new TcpClient("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port))
                using (TcpClient silent = listener.AcceptTcpClient())
                using (SessionChannel channel = new SessionChannel(client))
                {
                    NetworkStream stream = client.GetStream();
                    Task run = Task.Run(delegate
                    {
                        try { channel.Run(new BinaryReader(stream), new BinaryWriter(stream), delegate { }); }
                        catch (IOException) { }
                    });
                    Check(run.Wait(SessionChannel.TimeoutMs + 3000) && !channel.IsOpen, "silent peer timeout");
                }
            }
            finally { listener.Stop(); }
        }
    }
}
