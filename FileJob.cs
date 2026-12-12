using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;

namespace LanHandoff
{
    // The receiver chooses a new destination. Relative paths never contain a drive,
    // network share, alternate stream, traversal component or Windows device name.
    internal sealed partial class FileJob
    {
        internal sealed class Item { public string Name, Source; public long Length; public DateTime Modified; }
        public readonly List<Item> Items=new List<Item>();
        private readonly HashSet<string> _names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly Stopwatch Clock=new Stopwatch();
        public Guid Id=Guid.NewGuid();
        public int DropX=-1,DropY=0,Display=0;
        public long Total, Done;
        public bool Sending, Paused, Approved;
        public string Destination;
        public string Label { get { return Items.Count==1?Items[0].Name:"Подборка · "+Items.Count; } }
        private int _index;
        private long _offset;
        private FileStream _stream;
        private string _temp;
        private readonly List<string> _created=new List<string>();
        public bool Folder { get { return Items.Count!=1 || Items[0].Length<0; } }
        private int _nameBytes;

        private void Add(string name,long length,string source)
        {
            _nameBytes+=Encoding.UTF8.GetByteCount(name);
            if(length < -1 || length> (1L<<50) || Items.Count>=10000 || _nameBytes>1048576 ||
                name.Length>240 || !_names.Add(name)) throw new InvalidDataException("Недопустимый набор файлов или повтор имени.");
            foreach(string part in name.Split('\\'))
            {
                new Attachment {Name=part}.Validate();
                string stem=part.Split('.')[0].TrimEnd().ToUpperInvariant();
                if(stem=="CON" || stem=="PRN" || stem=="AUX" || stem=="NUL" || stem=="CONIN$" || stem=="CONOUT$" ||
                    (stem.Length==4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "0123456789¹²³".IndexOf(stem[3])>=0))
                    throw new InvalidDataException("Зарезервированное имя Windows.");
            }
            Items.Add(new Item {Name=name,Length=length,Source=source,Modified=source==null?DateTime.MinValue:File.GetLastWriteTimeUtc(source)});
            Total=checked(Total+Math.Max(0,length));
        }

        public static FileJob Create(string[] paths)
        {
            var job=new FileJob {Sending=true};
            if(paths==null || paths.Length==0) throw new InvalidDataException();
            foreach(var path in paths)
            {
                string full=Path.GetFullPath(path).TrimEnd('\\');
                if(full.StartsWith(@"\\") || full.Length<=3 || new DriveInfo(Path.GetPathRoot(full)).DriveType==DriveType.Network)
                    throw new IOException("Выберите локальный файл или папку.");
                job.Visit(full,Path.GetFileName(full));
            }
            return job;
        }

        private void Visit(string path,string name)
        {
            var flags=File.GetAttributes(path);
            if((flags&FileAttributes.ReparsePoint)!=0) throw new IOException("Ссылки и точки подключения не передаются.");
            bool dir=(flags&FileAttributes.Directory)!=0;
            Add(name,dir?-1:new FileInfo(path).Length,path);
            if(dir) foreach(string child in Directory.EnumerateFileSystemEntries(path))
                Visit(child,Path.Combine(name,Path.GetFileName(child)));
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Resuming); w.Write(DropX); w.Write(DropY); w.Write(Display);
            w.Write(Items.Count);
            foreach(var item in Items)
            {
                var bytes=Encoding.UTF8.GetBytes(item.Name);
                w.Write(bytes.Length); w.Write(bytes); w.Write(item.Length);
            }
        }
        public static FileJob Read(Guid id,BinaryReader r)
        {
            var job=new FileJob {Id=id,Resuming=r.ReadBoolean()};
            job.DropX=r.ReadInt32(); job.DropY=r.ReadInt32(); job.Display=r.ReadInt32();
            if(job.DropX< -1 || job.DropX>65535 || job.DropY<0 || job.DropY>65535) throw new InvalidDataException();
            int count=r.ReadInt32();
            if(count<1 || count>10000) throw new InvalidDataException();
            for(int i=0;i<count;i++)
            {
                int n=r.ReadInt32();
                if(n<1 || n>1024) throw new InvalidDataException();
                job.Add(new UTF8Encoding(false,true).GetString(r.ReadBytes(n)),r.ReadInt64(),null);
            }
            return job;
        }

        public void Prepare(string destination)
        {
            Destination=Path.GetFullPath(destination);
            if(Destination.StartsWith(@"\\") || File.Exists(Destination) || Directory.Exists(Destination))
                throw new IOException("Выберите новое имя в локальной папке.");
            CheckSpace(Destination,Total);
            string temp=Path.Combine(Path.GetDirectoryName(Destination),".handoff-"+Guid.NewGuid().ToString("N")+".part");
            if(Folder) Directory.CreateDirectory(temp);
            else _stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            _temp=temp;
        }

        // One request per block. No file content is loaded until the recipient accepts.
        public byte[] Pull()
        {
            while(_index<Items.Count)
            {
                var file=Items[_index];
                if(file.Length<=0) { _index++; continue; }
                if(_stream==null)
                {
                    if(File.GetLastWriteTimeUtc(file.Source)!=file.Modified || (File.GetAttributes(file.Source)&FileAttributes.ReparsePoint)!=0)
                        throw new IOException("Исходный файл изменился.");
                    _stream=File.OpenRead(file.Source);
                    if(_stream.Length!=file.Length) throw new IOException("Размер файла изменился.");
                }
                var bytes=new byte[(int)Math.Min(65536,file.Length-_offset)];
                int n=0;
                while(n<bytes.Length)
                {
                    int read=_stream.Read(bytes,n,bytes.Length-n);
                    if(read<=0) throw new EndOfStreamException();
                    n+=read;
                }
                Account(bytes);
                Done+=n; _offset+=n;
                if(_offset==file.Length) Next();
                return bytes;
            }
            return new byte[0];
        }

        private void Next()
        {
            if(_stream!=null) _stream.Dispose();
            _stream=null; _index++; _offset=0;
        }

        public bool Put(byte[] bytes)
        {
            if(_temp==null) throw new InvalidDataException();
            while(_index<Items.Count)
            {
                var file=Items[_index];
                if(_stream==null)
                {
                    string path=Folder?Path.Combine(_temp,file.Name):_temp;
                    if(file.Length<0)
                    {
                        Directory.CreateDirectory(path);
                        _created.Add(path);
                        Next(); continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    _stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    if(Folder) _created.Add(path);
                }
                if(file.Length==0){ Next(); continue; }
                if(bytes.Length==0 || bytes.Length>file.Length-_offset) throw new InvalidDataException();
                _stream.Write(bytes,0,bytes.Length);
                Account(bytes);
                Done+=bytes.Length; _offset+=bytes.Length;
                if(_offset==file.Length) Next();
                return false;
            }
            if(bytes.Length!=0 || Done!=Total) throw new InvalidDataException();
            if(Folder)
            {
                CheckTree(_temp,new HashSet<string>(_created,StringComparer.OrdinalIgnoreCase));
                Directory.Move(_temp,Destination);
            }
            else File.Move(_temp,Destination);
            _temp=null;
            return true;
        }

        public void Close()
        {
            _discarded=true;
            Clock.Stop();
            if(_hash!=null){_hash.Dispose();_hash=null;}
            try
            {
                if(_stream!=null) _stream.Dispose();
                if(_temp!=null)
                {
                    if(Folder)
                    {
                        // Never recursively delete unrelated contents added while disconnected.
                        for(int i=_created.Count-1;i>=0;i--)
                        {
                            string p=_created[i];
                            if(!File.Exists(p) && !Directory.Exists(p)) continue;
                            CheckLocation(p);
                            if(Directory.Exists(p)) Directory.Delete(p,false); else File.Delete(p);
                        }
                        Directory.Delete(_temp,false);
                    }
                    else File.Delete(_temp);
                }
            }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
        }
    }

    internal sealed class FilePipe
    {
        private readonly Action<InputPacket> _queue;
        public ResumeSlot Checkpoints;
        private long _requested;
        private FileJob _job;
        private bool _pending, _closed;
        public Func<bool> Allowed=()=>true;
        public Action<FileJob> Offer;
        public Action<int,int,int> Marker;
        public void Preview(int x,int y,int display)
        {
            if(Allowed()) _queue(new InputPacket {Type=WireMessage.DropPoint,A=x,B=y,Display=display});
        }
        public Action<FileJob,bool,string> Finished;
        public FilePipe(Action<InputPacket> queue){ _queue=queue; }
        public FileJob Active { get { lock(this) return _job; } }

        private void Send(WireMessage type,byte[] bytes=null)
        {
            _queue(new InputPacket { Type=type, Job=_job, Bytes=bytes, Stamp=_job.Done });
        }

        public void Start(FileJob job)
        {
            lock(this)
            {
                if(_job!=null || _closed || !Allowed()) throw new IOException("Передача занята или отключена.");
                if(Checkpoints!=null && Checkpoints.Peek!=null) throw new IOException("Сначала продолжите или отмените прерванную передачу.");
                _job=job; Send(WireMessage.Bundle);
            }
        }

        public void Retry(FileJob job)
        {
            if(!job.Sending || Checkpoints==null || Checkpoints.Claim(job.Id)!=job) return;
            try { job.VerifyCheckpoint(); Start(job); }
            catch
            {
                job.Close();
                lock(this) if(!_closed) _queue(new InputPacket {Type=WireMessage.CancelFile,Job=job});
                throw;
            }
        }

        public void Accept(FileJob job,string path)
        {
            lock(this)
            {
                if(_job!=job || job.Approved) return;
                if(path==null || !Allowed()){ Cancel(); return; }
                try
                {
                    if(job.Resuming)
                    {
                        if(job.Suspended || path!=job.Destination) throw new InvalidOperationException();
                    }
                    else job.Prepare(path);
                    job.Approved=true; job.Clock.Start();
                    Send(WireMessage.PullFile);
                }
                catch { Cancel(); throw; }
            }
        }

        public void Toggle()
        {
            lock(this)
            {
                if(_job==null || !_job.Approved) return;
                _job.Paused=!_job.Paused;
                if(_job.Paused) _job.Clock.Stop();
                else
                {
                    _job.Clock.Start();
                    if(_pending) Advance();
                }
            }
        }

        private void Advance()
        {
            _pending=_job.Paused;
            if(_pending) return;
            if(!_job.Sending) { Send(WireMessage.PullFile); return; }
            try { Send(WireMessage.FileBytes,_job.RequestedBlock(_requested)); }
            catch(Exception ex){ End(false,ex.Message,true); }
        }

        public void Cancel(){lock(this) End(false,"Отменено",true);}

        public void Discard(FileJob job)
        {
            lock(this)
            {
                if (_job == job) { Cancel(); return; }
                if (Checkpoints == null || Checkpoints.Claim(job.Id) != job) return;
                job.Close();
                if (!_closed) _queue(new InputPacket {Type=WireMessage.CancelFile, Job=job});
            }
        }
        public void Close()
        {
            lock(this)
            {
                _closed=true;
                if(_job!=null && Checkpoints!=null && Allowed())
                {
                    try
                    {
                        if(_job.Suspend())
                        {
                            Checkpoints.Hold(_job);
                            _job=null;
                            return;
                        }
                    }
                    catch(IOException) { }
                }
                End(false,"Связь прервана",false);
            }
        }
        private void End(bool ok,string message,bool notify)
        {
            var job=_job;
            if(job==null) return;
            if(notify) Send(ok?WireMessage.FileDone:WireMessage.CancelFile);
            _job=null; _pending=false; job.Close();
            if(Finished!=null) Finished(job,ok,message);
        }

        public void Read(WireMessage type,BinaryReader reader)
        {
            Guid id=new Guid(reader.ReadBytes(16));
            var incoming=type==WireMessage.Bundle?FileJob.Read(id,reader):null;
            long position=type==WireMessage.PullFile?reader.ReadInt64():0;
            byte[] data=null;
            if(type==WireMessage.FileBytes)
            {
                int n=reader.ReadInt32();
                if(n<0 || n>65536) throw new InvalidDataException();
                data=reader.ReadBytes(n);
                if(data.Length!=n) throw new EndOfStreamException();
            }
            lock(this)
            {
                if(_closed) return;
                if(incoming!=null)
                {
                    if(_job!=null || Offer==null || !Allowed())
                    {
                        _queue(new InputPacket {Type=WireMessage.CancelFile, Job=incoming}); return;
                    }
                    var saved=Checkpoints==null?null:Checkpoints.Peek;
                    if(incoming.Resuming)
                    {
                        if(saved==null || !saved.SameManifest(incoming) || Checkpoints.Claim(incoming.Id)!=saved)
                        { _queue(new InputPacket {Type=WireMessage.CancelFile,Job=incoming}); return; }
                        incoming=saved;
                    }
                    else if(saved!=null)
                    { _queue(new InputPacket {Type=WireMessage.CancelFile,Job=incoming}); return; }
                    _job=incoming;
                    Offer(incoming); return;
                }
                if(type==WireMessage.CancelFile && Checkpoints!=null)
                {
                    var pending=Checkpoints.Claim(id);
                    if(pending!=null) { pending.Close(); return; }
                }
                if(_job==null || _job.Id!=id) return;
                if(!Allowed()){ Cancel(); return; }
                if(type==WireMessage.CancelFile){ End(false,"Передача отменена",false); return; }
                if(_job.Sending && type==WireMessage.PullFile)
                {
                    _requested=position;
                    if(!_job.Approved){ _job.Approved=true; _job.Clock.Start(); }
                    Advance();
                }
                else if(_job.Sending && type==WireMessage.FileDone && _job.Done==_job.Total && _job.Approved)
                    End(true,"Доставлено",false);
                else if(!_job.Sending && data!=null && _job.Approved)
                {
                    try
                    {
                        if(_job.Put(data)) End(true,"Сохранено",true);
                        else Advance();
                    }
                    catch(Exception ex){ End(false,ex.Message,true); }
                }
                else throw new InvalidDataException();
            }
        }
    }
}
