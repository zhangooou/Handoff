using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace LanHandoff
{
    internal static partial class ControlChannelSelfTest
    {
        private static byte[] HashFile(string path)
        {
            using(var hash=new SHA256Cng())
            using(var stream=File.OpenRead(path)) return hash.ComputeHash(stream);
        }

        private static void TestInterruptedTransfer(bool large)
        {
            var root=Path.Combine(Path.GetTempPath(),"LanHandoff-Resume-"+Guid.NewGuid().ToString("N"));
            string source=Path.Combine(root,"folder"), dest=Path.Combine(root,"received");
            string file=Path.Combine(source,"data.bin");
            var bytes=large?(1L<<32)+58321:4*1024*1024+27;
            Directory.CreateDirectory(source);
            Device device=null;
            var store=new DeviceStore(root);
            try
            {
                FileJob.CheckSpace(file,2*bytes+1024*1024);
                using(var stream=File.Create(file))
                {
                    stream.SetLength(bytes);
                    var buffer=new byte[65536];
                    var random=new Random(548);
                    for(long position=0;position<bytes;position+=1024*1024)
                    {
                        random.NextBytes(buffer);
                        stream.Position=position;
                        stream.Write(buffer,0,(int)Math.Min(bytes-position,buffer.Length));
                    }
                }
                Directory.CreateDirectory(Path.Combine(source,"empty"));
                File.WriteAllText(Path.Combine(source,"текст.txt"),"Привет");
                using(var server=new TargetServer(delegate{},delegate{}))
                {
                    server.Access=store.Prefs.Controller;
                    int port=server.Start(0,true,store);
                    using(var client=new ControllerClient(delegate{},delegate{},delegate{}))
                    {
                        client.ConnectAsync("127.0.0.1",port,server.PairingCode,fp=>fp==server.Fingerprint,true).GetAwaiter().GetResult();
                        device=client.Paired;
                        var sink=server.Transfers.Files;
                        sink.Offer=j=>{sink.Accept(j,dest);sink.Toggle();};
                        client.Transfers.Files.Start(FileJob.Create(new[]{source}));
                        Check(SpinWait.SpinUntil(()=>sink.Active!=null && sink.Active.Done>0,5000),"resume initial block");
                    }
                    Check(SpinWait.SpinUntil(()=>store.Prefs.Controller.Resume.Peek!=null && !server.IsClientConnected,5000),"interrupted receiver");
                    Check(!Directory.Exists(dest) && device.Options.Resume.Peek!=null,"interrupted sender");
                }
                var suspended=device.Options.Resume.Peek;
                Check(suspended.Done==65536,"saved offset");
                using(var server=new TargetServer(delegate{},delegate{}))
                using(var client=new ControllerClient(delegate{},delegate{},delegate{}))
                {
                    server.Access=store.Prefs.Controller;
                    int port=server.Start(0,true,store);
                    client.ConnectAsync("127.0.0.1",port,null,fp=>false,true,device).GetAwaiter().GetResult();
                    var sink=server.Transfers.Files;
                    int receipt=0;
                    sink.Offer=j=>
                    {
                        Check(j.Resuming && j.Done==65536,"reused receiver offset");
                        j.VerifyCheckpoint();
                        sink.Accept(j,j.Destination);
                    };
                    client.Transfers.Files.Finished=(j,ok,msg)=>Interlocked.Exchange(ref receipt,ok?1:-1);
                    client.Transfers.Files.Retry(suspended);
                    Check(SpinWait.SpinUntil(()=>receipt!=0,large?600000:11000) && receipt==1,"resume on new TLS connection");
                }
                var output=Path.Combine(dest,"folder","data.bin");
                Check(new FileInfo(output).Length==bytes && Directory.Exists(Path.Combine(dest,"folder","empty")),"size and folder restored");
                byte[] digest=HashFile(file);
                Check(digest.SequenceEqual(HashFile(output)),"SHA-256 after resume");
                if(large) File.WriteAllText(Path.Combine(root,"..","LanHandoff-large-result.txt"),
                    bytes+" bytes; SHA-256 "+BitConverter.ToString(digest).Replace("-",""));
            }
            finally
            {
                store.Prefs.Controller.Resume.Clear(true);
                if(device!=null) device.Options.Resume.Clear(true);
                Directory.Delete(root,true);
            }
        }

        private static void TestChangedFile()
        {
            var root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"LanHandoff-Changed-"+Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                var child=Directory.CreateDirectory(Path.Combine(root,"подпапка")).FullName;
                Check(MainForm.DropChild(root,"подпапка")==child && MainForm.DropChild(root,"..")==null &&
                    MainForm.DropChild(root,"missing")==null && MainForm.DropChild(root,"")==root,"Explorer child target");
                var path=Path.Combine(root,"example.bin");
                File.WriteAllBytes(path,new byte[70000]);
                var previous=File.GetLastWriteTimeUtc(path);
                var job=FileJob.Create(new[]{path});
                job.Approved=true;
                job.Pull();
                Check(job.Suspend(),"checkpoint");
                using(var stream=File.OpenWrite(path)) stream.WriteByte(17);
                File.SetLastWriteTimeUtc(path,previous);
                bool rejected=false;
                try { job.VerifyCheckpoint(); } catch(IOException){rejected=true;}
                finally {job.Close();}
                Check(rejected,"same-size content change");
                var left=new ResumeSlot();
                var right=new ResumeSlot();
                var receiver=new FilePipe(delegate{}) {Checkpoints=right};
                var sender=new FilePipe(packet=>
                {
                    using(var reader=new BinaryReader(new MemoryStream(packet.Job.Id.ToByteArray())))
                        receiver.Read(packet.Type,reader);
                }) {Checkpoints=left};
                var pending=FileJob.Create(new[]{path});
                left.Hold(pending);
                right.Hold(new FileJob {Id=pending.Id});
                sender.Discard(new FileJob());
                Check(left.Peek==pending && right.Peek!=null,"ignore stale cancellation");
                sender.Discard(pending);
                Check(left.Peek==null && right.Peek==null,"clear both checkpoints");
                var destination=new FileJob();
                bool occupied=false, full=false;
                try{destination.Prepare(path);}catch(IOException){occupied=true;}
                try{FileJob.CheckSpace(path,long.MaxValue);}catch(IOException){full=true;}
                Check(occupied && full && File.ReadAllBytes(path)[0]==17,"disk space and overwrite protection");
                destination.Close();
            }
            finally {Directory.Delete(root,true);}
        }
    }
}
