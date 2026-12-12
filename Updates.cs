using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyVersion("2.2.0.0")]
[assembly: AssemblyFileVersion("2.2.0.0")]
[assembly: AssemblyProduct("LanHandoff")]

namespace LanHandoff
{
    internal static class Updates
    {
        public const string Page = "https://github.com/zhangooou/Handoff/releases/latest";
        private const string Api = "https://api.github.com/repos/zhangooou/Handoff/releases/latest";
        private const string Download = "https://github.com/zhangooou/Handoff/releases/download/";
        private const int Limit = 16 * 1024 * 1024;
        public static readonly Version Current = typeof(Updates).Assembly.GetName().Version;

        // RSA public key from LanHandoff.cer in the published v1.3.1 package.
        private const string Modulus = "qYSmFsnL3VH8GTjaXeykFJoHCQVYISVXAwnwFqygMDJR98ylGwrlqSmRhhVz89GLxbWdgdqSH9K9K5QeM1gJQ1Q/4+iuuwokv7gJfIobgccRBPn2o4+OffGQCqoj6xcR9h6wBYJtSOp2ZzF7HW+mhkgtxcQSlUajmd7aMuEj/gY3y0z5uCjQ6yWzB/G89Xj5XSnvMCKEbfpKRMF1/rHTEHQgE/X4HQb6B+iSZfLNQfsOuIPKTi/9QbiiBSN5Z9/jkH2fNX0Vdpeq3497TcQKcVTpmcnG3WTlGEUhuKBUgSEapkjlo6CSdQVzUo+W0pGj0z+4Sw0LmoVdOKq55VPMxQ==";

        [DataContract]
        internal sealed class Asset
        {
            [DataMember] public string name { get; set; }
            [DataMember] public string digest { get; set; }
            [DataMember] public long size { get; set; }
        }

        [DataContract]
        internal sealed class Release
        {
            [DataMember(IsRequired=true)] public string tag_name { get; set; }
            [DataMember(IsRequired=true)] public bool prerelease { get; set; }
            [DataMember(IsRequired=true)] public bool draft { get; set; }
            [DataMember(IsRequired=true)] public Asset[] assets { get; set; }
            public Version Version;
            public Asset Binary;
        }

        private static byte[] Fetch(string url, int limit)
        {
            for (int n=0; n<4; n++)
            {
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.UserAgent = "LanHandoff/" + Current.ToString(3);
                request.Timeout = request.ReadWriteTimeout = 12000;
                request.AllowAutoRedirect = false;
                using (var reply = (HttpWebResponse)request.GetResponse())
                {
                    if (reply.StatusCode == HttpStatusCode.Found || reply.StatusCode == HttpStatusCode.MovedPermanently)
                    {
                        var uri = new Uri(reply.Headers["Location"]);
                        if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.UserInfo != "" ||
                            uri.Host != "release-assets.githubusercontent.com") throw new InvalidDataException();
                        url = uri.AbsoluteUri;
                        continue;
                    }
                    if (reply.StatusCode != HttpStatusCode.OK || reply.ContentLength > limit) throw new InvalidDataException();
                    using (var stream = reply.GetResponseStream())
                    using (var data = new MemoryStream())
                    {
                        var buffer = new byte[16384];
                        int count;
                        while ((count = stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (data.Length + count > limit) throw new InvalidDataException();
                            data.Write(buffer, 0, count);
                        }
                        return data.ToArray();
                    }
                }
            }
            throw new InvalidDataException();
        }

        public static Release Latest() { return Parse(Fetch(Api, 1024 * 1024)); }

        public static Release Parse(byte[] json)
        {
            Release release;
            using (var stream = new MemoryStream(json))
                release = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(stream);
            if (release == null || release.assets == null || release.tag_name == null) throw new InvalidDataException();
            if (release.draft || release.prerelease || !Regex.IsMatch(release.tag_name, @"\Av[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")) return null;
            release.Version = new Version(release.tag_name.Substring(1) + ".0");
            if (release.Version <= Current) return null;
            var exe = Array.Find(release.assets, a => a != null && a.name == "LanHandoff.exe");
            if (exe != null && exe.size > 0 && exe.size <= Limit &&
                Regex.IsMatch(exe.digest ?? "", @"\Asha256:[a-fA-F0-9]{64}\z") &&
                Array.Exists(release.assets, a => a != null && a.name == "LanHandoff.exe.sig" && a.size == 256))
                release.Binary = exe;
            return release;
        }

        public static bool Verified(byte[] data, byte[] signature, string digest, RSA key)
        {
            byte[] hash;
            using (var sha = SHA256.Create()) hash = sha.ComputeHash(data);
            return string.Equals("sha256:" + BitConverter.ToString(hash).Replace("-", ""), digest, StringComparison.OrdinalIgnoreCase)
                && key.VerifyHash(hash, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }

        public static byte[] GetBinary(Release release)
        {
            string url = Download + release.tag_name + "/LanHandoff.exe";
            var data = Fetch(url, (int)release.Binary.size);
            var signature = Fetch(url + ".sig", 256);
            using (var key = RSA.Create())
            {
                key.ImportParameters(new RSAParameters { Modulus = Convert.FromBase64String(Modulus), Exponent = new byte[] { 1, 0, 1 } });
                if (data.Length != release.Binary.size || !Verified(data, signature, release.Binary.digest, key))
                    throw new InvalidDataException("Подпись или контрольная сумма обновления не совпала.");
            }
            return data;
        }

        public static void Install(string path, byte[] data, Version expected)
        {
            string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string backup = path + "." + Guid.NewGuid().ToString("N") + ".bak";
            var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (output)
                {
                    output.Write(data, 0, data.Length);
                    output.Flush(true);
                }
                var info = FileVersionInfo.GetVersionInfo(stage);
                if (info.ProductName != "LanHandoff" || info.FileVersion != expected.ToString())
                    throw new InvalidDataException("Версия файла не совпала с релизом.");
                File.Replace(stage, path, backup);
            }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }
    }

    internal sealed partial class MainForm
    {
        private bool _checking;
        private byte[] _pendingUpdate;
        private Version _pendingVersion;
        private bool _manualUpdate;

        private async void CheckUpdates(Form owner)
        {
            bool manual = owner != null;
            if (_checking || _pendingUpdate != null)
            {
                if (manual) MessageBox.Show(owner, _checking ? "Идёт проверка обновлений." :
                    "Обновление готово. Выйдите из программы через трей.", "LanHandoff");
                return;
            }
            _checking = true;
            try
            {
                var release = await Task.Run(() => Updates.Latest());
                if (IsDisposed || (manual ? owner.IsDisposed || !owner.Visible : !_store.AutoUpdate)) return;
                if (release == null)
                {
                    if (manual) MessageBox.Show(owner, "Новых стабильных версий нет.", "LanHandoff " + Updates.Current.ToString(3));
                    return;
                }
                string title = "Доступна версия " + release.tag_name;
                if (release.Binary == null || Application.ExecutablePath.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (manual && MessageBox.Show(owner, "Требуется ручная установка. Открыть релиз на GitHub?",
                        title, MessageBoxButtons.YesNo) == DialogResult.Yes) Process.Start(Updates.Page);
                    else if (!manual) SetStatus(title + ". Откройте обновления в настройках.", false);
                    return;
                }
                if (manual && MessageBox.Show(owner, "Загрузить обновление и установить при выходе из приложения?",
                    title, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                var data = await Task.Run(() => Updates.GetBinary(release));
                if (IsDisposed || (!manual && !_store.AutoUpdate)) return;
                _pendingUpdate = data;
                _pendingVersion = release.Version;
                _manualUpdate = manual;
                string message = release.tag_name + " установится при выходе через трей.";
                SetStatus(message, false);
                if (manual && !owner.IsDisposed && owner.Visible) MessageBox.Show(owner, message, "LanHandoff");
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                string message = "Не удалось получить обновление. " + ex.Message;
                if (manual && !owner.IsDisposed && owner.Visible) MessageBox.Show(owner, message, "LanHandoff");
                else SetStatus(message, true);
            }
            finally { _checking = false; }
        }

        private void ApplyUpdateOnExit()
        {
            if (!_allowExit || _pendingUpdate == null || (!_manualUpdate && !_store.AutoUpdate)) return;
            try { Updates.Install(Application.ExecutablePath, _pendingUpdate, _pendingVersion); }
            catch (Exception ex) { MessageBox.Show("Обновление не установлено. " + ex.Message, "LanHandoff"); }
        }
    }
}
