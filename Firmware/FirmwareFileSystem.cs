using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace PolarisFlashTool;

internal sealed record FirmwareFile(string Path,ulong Id,long Size,string Kind);
internal abstract class FirmwareFileSystem(Stream input):IDisposable
{
    public const int MaxFile=32*1024*1024;
    protected Stream Input=>input;
    protected long Limit=input.Length;
    protected static void Need(bool valid,string why){if(!valid)throw new InvalidDataException(why);}
    protected static ushort H(ReadOnlySpan<byte> b,int o)=>BinaryPrimitives.ReadUInt16LittleEndian(b[o..]);
    protected static uint U(ReadOnlySpan<byte> b,int o)=>BinaryPrimitives.ReadUInt32LittleEndian(b[o..]);
    protected static ulong Q(ReadOnlySpan<byte> b,int o)=>BinaryPrimitives.ReadUInt64LittleEndian(b[o..]);
    protected void ReadAt(ulong pos,Span<byte> destination)
    {
        Need(pos<=(ulong)Limit&&(ulong)destination.Length<=(ulong)Limit-pos,"Диапазон вне файловой системы.");
        input.Position=(long)pos;input.ReadExactly(destination);
    }
    protected byte[] At(ulong pos,int n)
    {
        Need(n>=0&&pos<=(ulong)Limit&&(ulong)n<=(ulong)Limit-pos,"Диапазон вне файловой системы.");
        byte[] b=new byte[n];ReadAt(pos,b);return b;
    }
    protected static string Name(byte[] b)
    {
        string s=new UTF8Encoding(false,true).GetString(b);
        Need(s.Length>0&&s.Length<=255&&!s.Contains('/')&&!s.Contains('\\')&&!s.Any(char.IsControl),"Некорректное имя файла.");
        return s;
    }
    protected abstract ulong Root{get;}
    protected abstract FirmwareFile Describe(ulong id,string path);
    protected abstract IEnumerable<(string Name,ulong Id)> Children(ulong id);
    protected abstract byte[] Content(FirmwareFile file);
    public abstract string Format{get;}
    public IReadOnlyList<FirmwareFile> List()
    {
        var result=new List<FirmwareFile>();var seen=new HashSet<ulong>();var paths=new HashSet<string>(StringComparer.Ordinal);
        void Walk(ulong id,string path,int depth)
        {
            Need(depth<=48&&result.Count<30000&&path.Length<=4096,"Дерево превышает лимит.");
            var node=Describe(id,path);Need(paths.Add(path),"Дублирующийся путь.");
            result.Add(node);
            if(node.Kind!="Каталог")return;
            Need(seen.Add(id),"Цикл каталогов.");
            foreach(var child in Children(id))if(child.Name is not ("." or ".."))
                Walk(child.Id,path=="/"?"/"+child.Name:path+"/"+child.Name,depth+1);
        }
        Walk(Root,"/",0);return result;
    }
    public byte[] Read(FirmwareFile file)
    {
        var actual=Describe(file.Id,file.Path);
        Need(actual==file&&file.Kind=="Файл"&&file.Size>=0&&file.Size<=MaxFile,"Только обычный файл до 32 МиБ.");
        var data=Content(actual);Need(data.LongLength==file.Size,"Неполный файл.");return data;
    }
    public static FirmwareFileSystem Open(string path)
    {
        var s=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,64*1024,FileOptions.RandomAccess);
        try
        {
            RawImageGuard.RejectPadding(s);
            byte[] magic=new byte[4];s.ReadExactly(magic);s.Position=0;
            return magic.AsSpan().SequenceEqual("hsqs"u8)?new SquashReader(s):new ExtReader(s);
        }
        catch{s.Dispose();throw;}
    }
    public void Dispose()=>input.Dispose();
}
internal sealed class ExtReader:FirmwareFileSystem
{
    readonly ulong blocks;
    readonly uint inodes,first,perGroup,perInode;
    readonly int bs,inodeSize,descriptorSize;
    readonly bool wide,extents,fileType;
    readonly string format;
    readonly Dictionary<uint,byte[]> pointerCache=new();
    readonly Dictionary<ulong,ulong> inodeTables=new();
    public override string Format=>format;
    protected override ulong Root=>2;
    public ExtReader(Stream s):base(s)
    {
        var h=At(1024,1024);
        Need(H(h,56)==0xef53,"Не EXT/SquashFS.");
        uint shift=U(h,24),rev=U(h,76);Need(shift<=2&&rev<=1,"Неподдерживаемая версия EXT.");
        uint compat=U(h,92),incompat=U(h,96),ro=U(h,100);
        wide=(incompat&0x80)!=0;extents=(incompat&0x40)!=0;fileType=(incompat&2)!=0;
        // Conservative supported subset: no recovery, meta_bg, bigalloc, inline
        // data, encryption, compression, external journal, or casefold.
        Need((compat&~0x3cu)==0&&(incompat&~0x2c2u)==0&&(ro&~0x47bu)==0,"Неподдерживаемые возможности EXT или требуется восстановление журнала.");
        Need((H(h,58)&1)!=0&&(H(h,58)&2)==0,"EXT не помечена чистой. Восстановление журнала не выполняется.");
        bs=1024<<(int)shift;blocks=U(h,4)|(wide?(ulong)U(h,336)<<32:0UL);
        inodes=U(h,0);first=U(h,20);perGroup=U(h,32);perInode=U(h,40);
        inodeSize=rev==0?128:H(h,88);
        descriptorSize=wide?H(h,254):32;
        format=extents||wide?"EXT4 (read-only subset)":(compat&4)!=0?"EXT3 (read-only)":"EXT2";
        Need(first==(bs==1024?1u:0u)&&blocks>first&&inodes>=2&&perGroup>0&&perInode>0&&inodeSize>=128&&inodeSize<=bs&&bs%inodeSize==0&&
            descriptorSize>=32&&descriptorSize<=bs&&bs%descriptorSize==0&&(!wide||descriptorSize>=64)&&blocks<=(ulong)Limit/(uint)bs,"Некорректная геометрия EXT или образ обрезан.");
        Limit=checked((long)(blocks*(uint)bs));
    }
    byte[] Inode(ulong id)
    {
        Need(id>0&&id<=inodes,"Неверный inode.");
        ulong group=(id-1)/perInode,index=(id-1)%perInode;
        Need(group<((ulong)blocks-first+perGroup-1)/perGroup,"Неверная группа inode.");
        if(!inodeTables.TryGetValue(group,out ulong table))
        {
            var descriptor=At((ulong)(first+1)*(uint)bs+group*(uint)descriptorSize,descriptorSize);
            table=U(descriptor,8)|(wide?(ulong)U(descriptor,40)<<32:0UL);
            Need(table>=first&&table<blocks&&table!=0,"Неверная таблица inode.");
            if(inodeTables.Count>=256)inodeTables.Clear();
            inodeTables[group]=table;
        }
        return At(checked(table*(uint)bs+index*(uint)inodeSize),inodeSize);
    }
    protected override FirmwareFile Describe(ulong id,string path)
    {
        var b=Inode(id);int mode=H(b,0)&0xf000;
        string kind=mode switch{0x8000=>"Файл",0x4000=>"Каталог",0xa000=>"Ссылка",_=>"Специальный"};
        ulong size=U(b,4);if(mode==0x8000)size|=(ulong)U(b,108)<<32;
        Need(size<=long.MaxValue,"Размер inode слишком велик.");
        return new(path,id,(long)size,kind);
    }
    byte[] Block(uint n){Need(n>=first&&n<blocks&&n!=0,"Блок EXT2 вне диапазона.");return At((ulong)n*(uint)bs,bs);}
    uint Pointer(uint block,ulong index,int depth)
    {
        if(block==0)return 0;
        uint slots=(uint)bs/4;ulong stride=1;for(int i=1;i<depth;i++)stride*=slots;
        Need(index/stride<slots,"Некорректный косвенный блок.");
        if(!pointerCache.TryGetValue(block,out var b)){if(pointerCache.Count>=128)pointerCache.Clear();pointerCache[block]=b=Block(block);}
        uint next=U(b,(int)(index/stride)*4);
        return depth==1?next:Pointer(next,index%stride,depth-1);
    }
    // Extent tree ranges must be ordered, bounded by the parent's logical
    // range, and free of cycles. Unwritten extents and holes read as zeros.
    byte[] ExtentData(byte[] inode,long size,bool directory)
    {
        byte[] output=new byte[(int)size];ulong logicalLimit=((ulong)size+(uint)bs-1)/(uint)bs;
        var seen=new HashSet<ulong>();int nodes=0;
        ulong filled=0;
        void Walk(byte[] node,int depth,ulong lower,ulong upper)
        {
            Need(++nodes<=8192&&depth<=5&&node.Length>=12&&H(node,0)==0xf30a&&H(node,6)==depth,"Некорректное дерево EXT4.");
            int count=H(node,2),max=H(node,4);
            Need(count<=max&&max<=(node.Length-12)/12&&(depth==0||count>0),"Некорректный extent header.");
            ulong previous=lower;
            for(int i=0;i<count;i++)
            {
                int pos=12+i*12;ulong logical=U(node,pos);
                Need(logical>=previous&&logical<upper,"Некорректный порядок extent.");
                if(depth==0)
                {
                    uint encoded=H(node,pos+4),length=encoded>32768?encoded-32768:encoded;
                    ulong physical=U(node,pos+8)|((ulong)H(node,pos+6)<<32);
                    Need(length>0&&logical+length<=upper&&physical>0&&physical<blocks&&length<=blocks-physical,"Extent вне допустимого диапазона.");
                    previous=logical+length;
                    ulong end=Math.Min(previous,logicalLimit);
                    if(logical>=end||encoded>32768)continue;
                    int offset=checked((int)(logical*(uint)bs));
                    int bytes=checked((int)Math.Min((end-logical)*(uint)bs,(ulong)size-(ulong)offset));
                    ReadAt(physical*(uint)bs,output.AsSpan(offset,bytes));filled+=(uint)bytes;
                }
                else
                {
                    ulong next=i+1<count?U(node,pos+12):upper;
                    ulong physical=U(node,pos+4)|((ulong)H(node,pos+8)<<32);
                    Need(next>logical&&next<=upper&&physical>0&&physical<blocks&&seen.Add(physical),"Некорректный индекс extent.");
                    Walk(At(physical*(uint)bs,bs),depth-1,logical,next);previous=next;
                }
            }
        }
        byte[] tree=inode.AsSpan(40,60).ToArray();
        Walk(tree,H(tree,6),0,1UL<<32);
        Need(!directory||filled==(ulong)size,"Каталог содержит недоступные, разреженные или unwritten блоки.");
        return output;
    }
    byte[] Data(ulong id,long size)
    {
        Need(size>=0&&size<=MaxFile,"Файл превышает лимит.");
        byte[] inode=Inode(id);
        uint flags=U(inode,32);
        Need((flags&0x10000804u)==0,"Сжатые, зашифрованные и inline inode не поддерживаются.");
        if((flags&0x80000)!=0){Need(extents,"Несогласованные флаги extent.");return ExtentData(inode,size,(H(inode,0)&0xf000)==0x4000);}
        byte[] output=new byte[(int)size];uint slots=(uint)bs/4;
        for(int done=0;done<output.Length;)
        {
            ulong i=(ulong)(done/bs);uint block;
            if(i<12)block=U(inode,40+(int)i*4);
            else
            {
                i-=12;ulong capacity=slots;int depth=1;
                while(i>=capacity&&depth<3){i-=capacity;capacity*=slots;depth++;}
                Need(i<capacity,"Размер не помещается в block map.");block=Pointer(U(inode,40+(11+depth)*4),i,depth);
            }
            int n=Math.Min(bs,output.Length-done);
            if(block!=0)
            {
                Need(block>=first&&block<blocks,"Блок EXT2 вне диапазона.");
                ReadAt((ulong)block*(uint)bs,output.AsSpan(done,n));
            }
            done+=n;
        }
        return output;
    }
    internal static void SelfTest()
    {
        const int bs=4096,sb=1024,root=2*bs+256,file=2*bs+512;
        byte[] image=new byte[32*bs];
        void W(int off,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(off),value);
        void S(int off,ushort value)=>BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(off),value);
        W(sb,16);W(sb+4,32);W(sb+24,2);W(sb+32,32);W(sb+40,16);S(sb+56,0xef53);S(sb+58,1);
        W(sb+76,1);S(sb+88,256);W(sb+92,4);W(sb+96,0x2c2);W(sb+100,0x400);S(sb+254,64);
        W(bs+8,2);
        void Header(int offset,ushort count,ushort max,ushort depth)
        {S(offset,0xf30a);S(offset+2,count);S(offset+4,max);S(offset+6,depth);}
        void Leaf(int off,uint logical,ushort length,uint physical){W(off,logical);S(off+4,length);W(off+8,physical);}
        S(root,0x41ed);W(root+4,bs);W(root+32,0x80000);Header(root+40,1,4,0);Leaf(root+52,0,1,5);
        // Directory entries: . .. and data.bin.
        W(5*bs,2);S(5*bs+4,12);image[5*bs+6]=1;image[5*bs+7]=2;image[5*bs+8]=(byte)'.';
        W(5*bs+12,2);S(5*bs+16,12);image[5*bs+18]=2;image[5*bs+19]=2;".."u8.CopyTo(image.AsSpan(5*bs+20));
        W(5*bs+24,3);S(5*bs+28,bs-24);image[5*bs+30]=8;image[5*bs+31]=1;"data.bin"u8.CopyTo(image.AsSpan(5*bs+32));
        S(file,0x81a4);W(file+4,3*bs);W(file+32,0x80000);
        Header(file+40,1,4,1);W(file+52,0);W(file+56,6);
        Header(6*bs,2,340,0);Leaf(6*bs+12,0,1,7);Leaf(6*bs+24,2,32769,8);
        Array.Fill(image,(byte)0x41,7*bs,bs);Array.Fill(image,(byte)0x42,8*bs,bs);
        using(var reader=new ExtReader(new MemoryStream(image)))
        {
            var data=reader.Read(reader.List().Single(x=>x.Path=="/data.bin"));
            if(data.Length!=3*bs||data.AsSpan(0,bs).IndexOfAnyExcept((byte)0x41)>=0||data.AsSpan(bs).IndexOfAnyExcept((byte)0)>=0)throw new Exception("EXT4 extent data");
        }
        W(6*bs+20,32);
        using(var reader=new ExtReader(new MemoryStream(image)))
        {
            bool rejected=false;
            try{reader.Read(reader.List().Single(x=>x.Path=="/data.bin"));}catch(InvalidDataException){rejected=true;}
            if(!rejected)throw new Exception("Out-of-range extent accepted");
        }
        W(sb+96,0x2c6);
        bool dirtyRejected=false;
        try{using var reader=new ExtReader(new MemoryStream(image));}catch(InvalidDataException){dirtyRejected=true;}
        if(!dirtyRejected)throw new Exception("Journal recovery accepted");
    }
    protected override byte[] Content(FirmwareFile file)=>Data(file.Id,file.Size);
    protected override IEnumerable<(string Name,ulong Id)> Children(ulong id)
    {
        var node=Describe(id,"");Need(node.Size<=8*1024*1024,"Каталог слишком большой.");
        var data=Data(id,node.Size);
        for(int pos=0;pos<data.Length;)
        {
            Need(data.Length-pos>=8,"Повреждённая запись каталога.");
            uint child=U(data,pos);int len=H(data,pos+4),nameLen=fileType?data[pos+6]:H(data,pos+6);
            Need(len>=8&&len%4==0&&len<=data.Length-pos&&len<=bs-pos%bs&&nameLen<=len-8,"Некорректный каталог EXT.");
            if(child!=0)yield return(Name(data.AsSpan(pos+8,nameLen).ToArray()),child);
            pos+=len;
        }
    }
}
internal sealed class SquashReader:FirmwareFileSystem
{
    readonly ulong inodeTable,dirTable,fragmentTable,root;readonly uint fragments;readonly int blockSize;
    readonly Dictionary<ulong,(byte[] Data,ulong Next)> meta=new();
    public override string Format=>"SquashFS 4.0 / zlib";
    protected override ulong Root=>root;
    public SquashReader(Stream s):base(s)
    {
        var h=At(0,96);
        Need(h.AsSpan(0,4).SequenceEqual("hsqs"u8)&&H(h,28)==4&&H(h,30)==0&&H(h,20)==1,"Поддерживается SquashFS 4.0 zlib.");
        uint size=U(h,12);Need(size>=4096&&size<=1048576&&(size&(size-1))==0,"Неверный блок SquashFS.");
        blockSize=(int)size;fragments=U(h,16);root=Q(h,32);
        ulong used=Q(h,40);Need(used>=96&&used<=(ulong)Limit,"Некорректная длина SquashFS.");Limit=(long)used;
        inodeTable=Q(h,64);dirTable=Q(h,72);fragmentTable=Q(h,80);
        Need(inodeTable>=96&&inodeTable<dirTable&&dirTable<used&&fragments<=1000000,"Некорректные таблицы SquashFS.");
    }
    static byte[] Inflate(byte[] b,int max)
    {
        using var z=new ZLibStream(new MemoryStream(b,false),CompressionMode.Decompress);byte[] output=new byte[max];
        int total=0;
        while(total<max){int n=z.Read(output,total,max-total);if(n==0)break;total+=n;}
        Need(z.ReadByte()==-1,"Распакованный блок превышает лимит.");
        return total==output.Length?output:output.AsSpan(0,total).ToArray();
    }
    (byte[] Data,ulong Next) Meta(ulong pos)
    {
        if(meta.TryGetValue(pos,out var cached))return cached;
        ushort header=H(At(pos,2),0);int size=header&0x7fff;
        Need(size>0&&size<=8192,"Некорректный metadata block.");
        byte[] raw=At(pos+2,size),data=(header&0x8000)!=0?raw:Inflate(raw,8192);
        Need(data.Length>0,"Пустой metadata block.");
        if(meta.Count>=128)meta.Clear();return meta[pos]=(data,pos+2+(uint)size);
    }
    byte[] Metadata(ulong pos,int offset,int count)
    {
        Need(count>=0&&count<=8*1024*1024&&offset>=0&&offset<8192,"Некорректный диапазон метаданных.");
        byte[] result=new byte[count];int done=0;
        while(done<count)
        {
            var m=Meta(pos);Need(offset<m.Data.Length,"Смещение метаданных вне блока.");
            int n=Math.Min(count-done,m.Data.Length-offset);m.Data.AsSpan(offset,n).CopyTo(result.AsSpan(done));done+=n;pos=m.Next;offset=0;
        }
        return result;
    }
    byte[] Inode(ulong id,int count)
    {
        ulong relative=id>>16;Need(relative<dirTable-inodeTable,"Inode вне таблицы.");
        return Metadata(inodeTable+relative,(int)(id&0xffff),count);
    }
    protected override FirmwareFile Describe(ulong id,string path)
    {
        var h=Inode(id,16);int type=H(h,0);ulong size=0;string kind="Специальный";
        switch(type)
        {
            case 1:kind="Каталог";size=H(Inode(id,32),24);break;
            case 8:kind="Каталог";size=U(Inode(id,40),20);break;
            case 2:kind="Файл";size=U(Inode(id,32),28);break;
            case 9:kind="Файл";size=Q(Inode(id,56),24);break;
            case 3:case 10:kind="Ссылка";break;
        }
        Need(type>=1&&type<=14&&size<=long.MaxValue,"Некорректный тип inode.");
        return new(path,id,(long)size,kind);
    }
    protected override IEnumerable<(string Name,ulong Id)> Children(ulong id)
    {
        var h=Inode(id,32);bool basic=H(h,0)==1;
        if(!basic)h=Inode(id,40);
        uint start=U(h,basic?16:24),length=basic?H(h,24):U(h,20);int offset=H(h,basic?26:34);
        Need(length>=3&&length-3<=8*1024*1024,"Некорректный размер каталога SquashFS.");
        byte[] data=Metadata(dirTable+start,offset,(int)length-3);int pos=0;
        while(pos<data.Length)
        {
            Need(data.Length-pos>=12,"Неполный заголовок каталога.");
            uint count=U(data,pos),block=U(data,pos+4);pos+=12;Need(count<256,"Слишком много записей каталога.");
            for(uint i=0;i<=count;i++)
            {
                Need(data.Length-pos>=8,"Неполная запись каталога.");
                int off=H(data,pos),n=H(data,pos+6)+1;pos+=8;Need(n<=256&&n<=data.Length-pos,"Неверное имя.");
                yield return(Name(data.AsSpan(pos,n).ToArray()),((ulong)block<<16)|(uint)off);pos+=n;
            }
        }
    }
    byte[] DataBlock(ulong pos,uint field,int max)
    {
        Need((field&0xfe000000u)==0,"Некорректный размер data block.");
        int n=(int)(field&0xffffff);Need(n>0&&n<=blockSize,"Неверный сжатый блок.");
        byte[] data=At(pos,n);data=(field&0x1000000)!=0?data:Inflate(data,max);
        Need(data.Length<=max,"Блок больше допустимого.");return data;
    }
    protected override byte[] Content(FirmwareFile file)
    {
        var h=Inode(file.Id,32);bool basic=H(h,0)==2;
        if(!basic)h=Inode(file.Id,56);
        ulong pos=basic?U(h,16):Q(h,16);uint fragment=U(h,basic?20:44),offset=U(h,basic?24:48);
        int size=(int)file.Size,full=size/blockSize,tail=size%blockSize;
        int count=full+(fragment==uint.MaxValue&&tail>0?1:0),header=basic?32:56;
        h=Inode(file.Id,checked(header+count*4));byte[] output=new byte[size];int done=0;
        for(int i=0;i<count;i++)
        {
            uint field=U(h,header+i*4);int n=Math.Min(blockSize,size-done);
            if(field!=0){var block=DataBlock(pos,field,n);Need(block.Length==n,"Неполный блок файла.");block.CopyTo(output,done);pos+=(field&0xffffff);}
            done+=n;
        }
        if(done<size)
        {
            Need(fragment<fragments&&fragmentTable<(ulong)Limit,"Неверный индекс фрагмента.");
            ulong block=Q(At(fragmentTable+(ulong)(fragment/512)*8,8),0);
            var entry=Metadata(block,(int)(fragment%512)*16,16);var data=DataBlock(Q(entry,0),U(entry,8),blockSize);
            Need((ulong)offset+(uint)(size-done)<=(ulong)data.Length,"Фрагмент вне блока.");
            data.AsSpan((int)offset,size-done).CopyTo(output.AsSpan(done));
        }
        return output;
    }
}

internal static class FirmwareImage
{
    // Stage only the chosen image, never an archive member name as a disk path.
    public static FirmwareFileSystem OpenDonor(EmbeddedTools assets,string model,string part,string path)
    {
        if(part is not ("rootfs" or "home" or "userdata"))throw new IOException("Неизвестный раздел.");
        string key=Models.DirectoryName(model),dir=Models.DirectoryFor(assets.Donors,model),name=part+".img";
        var catalog=DonorArchive.Load(Path.Combine(dir,"catalog.json"),model);
        var item=catalog.Entries.Single(e=>e.File==name);
        if(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace<item.Bytes+1048576)throw new IOException("Недостаточно места для временного IMG.");
        bool created=false;
        try
        {
            using(var zip=ZipFile.OpenRead(DonorPlugins.Require(assets,model)))
            {
                var members=zip.Entries.Where(e=>e.FullName==name).ToArray();
                if(members.Length!=1||members[0].Length!=item.Bytes)throw new IOException("Образ не соответствует каталогу.");
                using var source=members[0].Open();using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                created=true;
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buf=new byte[65536];long left=item.Bytes;
                while(left>0){int n=source.Read(buf,0,(int)Math.Min(left,buf.Length));if(n<=0)throw new IOException("Неполный IMG.");output.Write(buf,0,n);hash.AppendData(buf,0,n);left-=n;}
                if(source.ReadByte()!=-1||!Convert.ToHexString(hash.GetHashAndReset()).Equals(item.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("SHA-256 IMG не совпадает.");
                output.Flush(true);
            }
            return FirmwareFileSystem.Open(path);
        }
        catch
        {
            if(created)
            {
                try{File.Delete(path);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            }
            throw;
        }
    }
    public static string Digest(byte[] data)=>Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    public static void FullTest(EmbeddedTools assets)
    {
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-fs-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            foreach(string model in new[]{"PVCR 5004","PVCR 6001"})
            foreach(string part in new[]{"rootfs","home","userdata"})
            {
                string path=Path.Combine(dir,"image.img");
                using(var fs=OpenDonor(assets,model,part,path))
                {
                    var files=fs.List();if(files.Count<2)throw new Exception("Empty filesystem");
                    string? target=part=="rootfs"?"/etc/fstab":part=="home"?"/robot/program/bin/start.sh":null;
                    if(target!=null)
                    {
                        string hash=Digest(fs.Read(files.Single(e=>e.Path==target)));
                        string expected=part=="rootfs"?"fe69d54213a3d9f876bddf71b68ffc1170657c8c8d75961110d197777ba87685":
                            model=="PVCR 5004"?"8d1b6ce62911410587cf36f387b8c6c699d8c243f714764437efc064107ff7ed":"679b7c403e686c7b14598fadf4500eae6faa62ebe44652002b6025aba01c629c";
                        if(hash!=expected)throw new Exception("Donor filesystem SHA mismatch "+model+" "+part);
                    }
                }
                File.Delete(path);
            }
        }
        finally{Directory.Delete(dir,true);}
    }
}
