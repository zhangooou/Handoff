using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace LanHandoff
{
    // One in-memory checkpoint per trusted pairing. Never serialized into a workspace.
    internal sealed class ResumeSlot
    {
        private FileJob _saved;
        private bool _retired;
        public FileJob Peek { get { lock(this) return _saved; } }

        public void Hold(FileJob job)
        {
            lock(this)
            {
                Clear();
                if(_retired) job.Close();
                else _saved=job;
            }
        }

        public FileJob Claim(Guid id)
        {
            lock(this)
            {
                if(_saved==null || _saved.Id!=id) return null;
                var job=_saved;
                _saved=null;
                return job;
            }
        }

        public void Clear(bool retire=false)
        {
            lock(this)
            {
                if(retire) _retired=true;
                if(_saved!=null) _saved.Close();
                _saved=null;
            }
        }
    }

    internal sealed partial class FileJob
    {
        private SHA256 _hash=new SHA256Cng();
        private byte[] _checkpoint;
        private byte[] _lastBlock;
        private volatile bool _discarded;
        public bool Resuming {get; private set;}
        public bool Suspended {get; private set;}

        public bool SameManifest(FileJob other)
        {
            if(Id!=other.Id || Items.Count!=other.Items.Count || Sending) return false;
            for(int i=0;i<Items.Count;i++)
                if(Items[i].Name!=other.Items[i].Name || Items[i].Length!=other.Items[i].Length) return false;
            return true;
        }

        private void Account(byte[] bytes)
        {
            _hash.TransformBlock(bytes,0,bytes.Length,null,0);
            if(Sending) _lastBlock=bytes;
        }

        public bool Suspend()
        {
            if(!Approved || Done==0 || _hash==null) return false;
            Clock.Stop();
            if(_stream!=null) { _stream.Dispose(); _stream=null; }
            _hash.TransformFinalBlock(new byte[0],0,0);
            _checkpoint=_hash.Hash;
            _hash.Dispose();
            _hash=null;
            Paused=Approved=false;
            Suspended=Resuming=true;
            return true;
        }

        private static void CheckLocation(string path)
        {
            var info=new FileInfo(path);
            if((info.Attributes&FileAttributes.ReparsePoint)!=0) throw new IOException("Файл заменён ссылкой.");
            for(var parent=info.Directory;parent!=null;parent=parent.Parent)
                if((parent.Attributes&FileAttributes.ReparsePoint)!=0) throw new IOException("Путь содержит ссылку.");
        }

        private static void CheckTree(string root,HashSet<string> expected)
        {
            foreach(string path in Directory.EnumerateFileSystemEntries(root))
            {
                if(!expected.Contains(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("Состав временной папки изменился.");
                if(Directory.Exists(path)) CheckTree(path,expected);
            }
        }

        public static void CheckSpace(string path,long remaining)
        {
            var drive=new DriveInfo(Path.GetPathRoot(path));
            if(drive.DriveType==DriveType.Network || drive.AvailableFreeSpace<remaining)
                throw new IOException("Выберите локальную папку с достаточным свободным местом.");
        }

        // Recompute the state instead of trusting an offset read from the network.
        public void VerifyCheckpoint()
        {
            if(_discarded || !Suspended || _checkpoint==null) throw new InvalidOperationException();
            if(!Sending)
            {
                if(File.Exists(Destination) || Directory.Exists(Destination))
                    throw new IOException("Имя назначения уже занято.");
                CheckSpace(Destination,Total-Done);
                CheckLocation(_temp);
            }
            var buffer=new byte[131072];
            var expected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using(var check=new SHA256Cng())
            {
                _hash=new SHA256Cng();
                long verified=0;
                for(int i=0;i<Items.Count;i++)
                {
                    var item=Items[i];
                    bool partial=i==_index && _offset>0;
                    if(!Sending && i>=_index && !partial) break;
                    string path=Sending?item.Source:Folder?Path.Combine(_temp,item.Name):_temp;
                    CheckLocation(path);
                    expected.Add(path);
                    if(item.Length<0)
                    {
                        if(!Directory.Exists(path)) throw new IOException("Папка изменилась.");
                        continue;
                    }
                    long length=i<_index?item.Length:partial?_offset:0;
                    if(Sending && File.GetLastWriteTimeUtc(path)!=item.Modified)
                        throw new IOException("Исходный файл изменился.");
                    var stream=new FileStream(path,FileMode.Open,Sending?FileAccess.Read:FileAccess.ReadWrite,
                        Sending?FileShare.Read:FileShare.None);
                    try
                    {
                        if(stream.Length!=(Sending?item.Length:length)) throw new IOException("Изменился размер файла.");
                        while(length>0)
                        {
                            if(_discarded) throw new OperationCanceledException();
                            int n=stream.Read(buffer,0,(int)Math.Min(buffer.Length,length));
                            if(n==0) throw new EndOfStreamException();
                            check.TransformBlock(buffer,0,n,null,0);
                            _hash.TransformBlock(buffer,0,n,null,0);
                            verified+=n;
                            length-=n;
                        }
                        if(partial) { _stream=stream; stream=null; }
                    }
                    finally { if(stream!=null) stream.Dispose(); }
                }
                if(!Sending && Folder) CheckTree(_temp,expected);
                check.TransformFinalBlock(new byte[0],0,0);
                if(verified!=Done || !check.Hash.SequenceEqual(_checkpoint))
                    throw new IOException("Данные изменились. Отправьте файлы заново.");
            }
            if(_discarded) throw new OperationCanceledException();
            Suspended=false;
        }

        public byte[] RequestedBlock(long position)
        {
            if(position==Done) return Pull();
            // At most one block can be in flight when TLS closes.
            if(Resuming && _lastBlock!=null && position==Done-_lastBlock.Length)
                return _lastBlock;
            throw new InvalidDataException("Части передачи не совпадают.");
        }
    }
}
