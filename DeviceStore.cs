using System;
using System.IO;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace LanHandoff
{
    internal sealed class Device
    {
        public string Host;
        public DeviceOptions Options = new DeviceOptions();
        public string Caption { get { return string.IsNullOrWhiteSpace(Options.Name)?Host:Options.Name; } }
        public int Port;
        public string Pin;
        public byte[] Secret;
        public PeerPlacement Side;
        public Placement Layout = new Placement();
        public override string ToString() { return Caption + "  ·  " + (Caption==Host?Port.ToString():Host); }
    }

    // The settings and keys are encrypted for the current Windows user. No PINs are stored.
    internal sealed class DeviceStore
    {
        private readonly string _path;
        private byte[] _certificate;
        private byte[] _allowed;
        public readonly List<Device> Devices = new List<Device>();
        public bool Automatic, Receiver, Game, Fullscreen, Discoverable;
        public List<GameProfile> Games = new List<GameProfile>();
        public bool Light;
        public bool AutoUpdate;
        public Preferences Prefs = new Preferences();
        public bool KeepHistory = true;
        public readonly List<TransferRecord> History = new List<TransferRecord>();

        public void Record(TransferRecord entry)
        {
            lock (this)
            {
                if (!KeepHistory) return;
                History.Insert(0, entry);
                if (History.Count > 50) History.RemoveAt(50);
                Save();
            }
        }
        public int AccentIndex;
        public bool MatchPointer = true;
        public int ListenPort = 24800;
        public string Preferred = "";
        public bool HasController { get { lock (this) return _allowed != null; } }

        public DeviceStore(string directory)
        {
            _path = Path.Combine(directory, "devices-v3.bin");
            if (!File.Exists(_path)) return;
            byte[] bytes = ProtectedData.Unprotect(File.ReadAllBytes(_path), null, DataProtectionScope.CurrentUser);
            using (BinaryReader r = new BinaryReader(new MemoryStream(bytes)))
            {
                if (r.ReadInt32() != 3) throw new InvalidDataException("Версия профиля не поддерживается.");
                Automatic = r.ReadBoolean(); Receiver = r.ReadBoolean(); Game = r.ReadBoolean();
                Fullscreen = r.ReadBoolean(); Discoverable = r.ReadBoolean();
                ListenPort = r.ReadInt32(); Preferred = r.ReadString();
                _certificate = Blob(r,65536);
                _allowed = Blob(r,32);
                int count = r.ReadInt32();
                if (count < 0 || count > 32) throw new InvalidDataException();
                for (int i = 0; i < count; i++)
                    Devices.Add(new Device { Host = r.ReadString(), Port = r.ReadInt32(), Pin = r.ReadString(),
                        Secret = Blob(r,32), Side = (PeerPlacement)r.ReadInt32() });
                foreach(Device existing in Devices) existing.Options.Restore=existing.Pin==Preferred;
                // Earlier profiles ended immediately after the device list.
                if (r.BaseStream.Position < r.BaseStream.Length)
                    foreach (Device d in Devices)
                    {
                        d.Layout.Source = r.ReadInt32();
                        d.Layout.Destination = r.ReadInt32();
                        d.Layout.Scale = Math.Max(25, Math.Min(200, r.ReadInt32()));
                        d.Layout.Offset = r.ReadInt32();
                    }
                if (r.BaseStream.Position < r.BaseStream.Length) MatchPointer = r.ReadBoolean();
                if (r.BaseStream.Position < r.BaseStream.Length)
                {
                    int games = r.ReadInt32();
                    if (games < 0 || games > 64) throw new InvalidDataException();
                    for (int i=0; i<games; i++)
                        Games.Add(new GameProfile { Name=r.ReadString(), Pause=r.ReadBoolean(), Speed=r.ReadInt32() });
                    if (r.BaseStream.Position < r.BaseStream.Length)
                    {
                        Light = r.ReadBoolean();
                        AccentIndex = Math.Max(0, Math.Min(4, r.ReadInt32()));
                    }
                    if (r.BaseStream.Position < r.BaseStream.Length)
                    {
                        KeepHistory = r.ReadBoolean();
                        int entries = r.ReadInt32();
                        if (entries < 0 || entries > 50) throw new InvalidDataException();
                        for (int i=0; i<entries; i++) History.Add(TransferRecord.Read(r));
                        if (r.BaseStream.Position < r.BaseStream.Length) AutoUpdate = r.ReadBoolean();
                        if (r.BaseStream.Position < r.BaseStream.Length)
                        {
                            var json=new System.Web.Script.Serialization.JavaScriptSerializer();
                            Prefs=json.Deserialize<Preferences>(r.ReadString());
                            foreach(var device in Devices)
                            {
                                device.Options=json.Deserialize<DeviceOptions>(r.ReadString());
                                device.Layout.Free=r.ReadBoolean();
                                device.Layout.X=r.ReadInt32();
                                device.Layout.Y=r.ReadInt32();
                            }
                        }
                    }
                }
            }
        }

        private static byte[] Blob(BinaryReader r, int max)
        {
            int n = r.ReadInt32();
            if (n == 0) return null;
            if (n < 0 || n > max) throw new InvalidDataException();
            byte[] data = r.ReadBytes(n);
            if (data.Length != n) throw new EndOfStreamException();
            return data;
        }

        private static void Blob(BinaryWriter w, byte[] bytes)
        {
            w.Write(bytes == null ? 0 : bytes.Length);
            if (bytes != null) w.Write(bytes);
        }

        public void Save()
        {
            lock (this)
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(stream))
            {
                w.Write(3);
                w.Write(Automatic); w.Write(Receiver); w.Write(Game); w.Write(Fullscreen); w.Write(Discoverable);
                w.Write(ListenPort); w.Write(Preferred);
                Blob(w, _certificate); Blob(w, _allowed); w.Write(Devices.Count);
                foreach (Device d in Devices)
                {
                    w.Write(d.Host); w.Write(d.Port); w.Write(d.Pin); Blob(w,d.Secret); w.Write((int)d.Side);
                }
                foreach (Device d in Devices)
                {
                    w.Write(d.Layout.Source); w.Write(d.Layout.Destination);
                    w.Write(d.Layout.Scale); w.Write(d.Layout.Offset);
                }
                w.Write(MatchPointer);
                w.Write(Games.Count);
                foreach (var p in Games) { w.Write(p.Name); w.Write(p.Pause); w.Write(p.Speed); }
                w.Write(Light); w.Write(AccentIndex);
                w.Write(KeepHistory); w.Write(History.Count);
                foreach (var item in History) item.Write(w);
                w.Write(AutoUpdate);
                var json=new System.Web.Script.Serialization.JavaScriptSerializer();
                w.Write(json.Serialize(Prefs));
                foreach(var device in Devices)
                {
                    w.Write(json.Serialize(device.Options));
                    w.Write(device.Layout.Free); w.Write(device.Layout.X); w.Write(device.Layout.Y);
                }
                w.Flush();
                byte[] bytes = ProtectedData.Protect(stream.ToArray(), null, DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                string temp = _path + "." + Guid.NewGuid().ToString("N");
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(_path)) File.Replace(temp, _path, null);
                else File.Move(temp, _path);
            }
        }

        public X509Certificate2 Identity()
        {
            lock (this)
            {
                if (_certificate != null)
                {
                    var cert = new X509Certificate2(_certificate, (string)null, X509KeyStorageFlags.UserKeySet);
                    if (cert.NotAfter > DateTime.Now.AddDays(1)) return cert;
                    cert.Dispose();
                    _allowed = null;
                }
                var fresh = CertificateFactory.CreateEphemeral(365);
                _certificate = fresh.Export(X509ContentType.Pfx);
                Save();
                return fresh;
            }
        }

        public void RevokeController()
        {
            lock(this)
            {
                _allowed=null; _certificate=null; Receiver=false;
                Prefs.Controller.Resume.Clear(true);
                Prefs.Controller.Resume=new ResumeSlot();
                Save();
            }
        }

        public void Forget()
        {
            lock (this)
            {
                _allowed = _certificate = null;
                Automatic = false; Preferred = "";
                foreach(var device in Devices) device.Options.Resume.Clear(true);
                Prefs.Controller.Resume.Clear(true);
                Prefs.Controller.Resume=new ResumeSlot();
                Devices.Clear(); Prefs.Spaces.Clear();
                Save();
            }
        }

        public void Remember(Device d)
        {
            lock (this)
            {
                Devices.RemoveAll(item => item.Pin == d.Pin);
                if (Devices.Count >= 32) Devices.RemoveAt(0);
                Devices.Add(d); Preferred = d.Pin;
                Save();
            }
        }

        public byte[] Issue()
        {
            lock (this)
            {
                byte[] next = RandomBytes();
                byte[] previous = _allowed;
                _allowed = next;
                try { Save(); }
                catch { _allowed = previous; throw; }
                return next;
            }
        }

        public static byte[] RandomBytes()
        {
            byte[] bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return bytes;
        }

        public static byte[] Proof(byte[] secret, byte[] nonce)
        {
            if (nonce.Length != 32 || secret.Length != 32) throw new InvalidDataException();
            using (var mac = new HMACSHA256(secret)) return mac.ComputeHash(nonce);
        }

        public bool Verify(byte[] nonce, byte[] response)
        {
            lock (this)
            {
                if (_allowed == null || response.Length != 32) return false;
                byte[] expected = Proof(_allowed, nonce);
                int mismatch = 0;
                for (int i = 0; i < 32; i++) mismatch |= response[i] ^ expected[i];
                return mismatch == 0;
            }
        }
    }
}
