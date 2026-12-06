using System.Buffers.Binary;
using System.Text;
namespace PolarisFlashTool;

// Read-only metadata inspection. No mount, journal replay, metadata-checksum
// validation, repair or assertion of filesystem consistency.
internal static class ExtMetadata
{
    static ushort H(ReadOnlySpan<byte> b,int i)=>BinaryPrimitives.ReadUInt16LittleEndian(b[i..]);
    static uint U(ReadOnlySpan<byte> b,int i)=>BinaryPrimitives.ReadUInt32LittleEndian(b[i..]);
    internal static string? Inspect(Stream input,long offset,long available,long declared)
    {
        if(offset<0||available<0||declared<available||offset>input.Length||available>input.Length-offset)throw new IOException("Недопустимый диапазон EXT.");
        if(available<2048)return null;
        long original=input.Position;
        byte[]? Read(ulong pos,int count)
        {
            if(pos>(ulong)available||(ulong)count>(ulong)available-pos)return null;
            byte[] data=new byte[count];input.Position=checked(offset+(long)pos);input.ReadExactly(data);return data;
        }
        try
        {
            byte[] sb=Read(1024,1024)!;
            if(H(sb,56)!=0xef53)return null;
            uint shift=U(sb,24),compat=U(sb,92),incompat=U(sb,96),ro=U(sb,100);
            bool extents=(incompat&0x40)!=0,wide=(incompat&0x80)!=0;
            string format=extents||wide?"EXT4 (features)":(compat&4)!=0?"EXT3 (journal)":"EXT2-compatible";
            var report=new StringBuilder($"{format}; superblock; label={Encoding.ASCII.GetString(sb,120,16).TrimEnd('\0')}\r\nFeatures compat=0x{compat:X}, incompat=0x{incompat:X}, ro=0x{ro:X}\r\n");
            if(shift>6)return report.AppendLine("Неподдерживаемый размер блока.").ToString();
            uint bs=1024u<<(int)shift,first=U(sb,20),inodes=U(sb,0),perGroup=U(sb,32),perInode=U(sb,40);
            ulong blocks=U(sb,4)|(wide?(ulong)U(sb,336)<<32:0UL);
            int inodeSize=U(sb,76)==0?128:H(sb,88),desc=wide?H(sb,254):32;
            if(blocks==0||blocks>(ulong)declared/bs||first!=(bs==1024?1u:0u)||inodes<2||perGroup==0||perInode<2||inodeSize<128||inodeSize>bs||bs%inodeSize!=0||desc<32||desc>bs||wide&&desc<64)
                return report.AppendLine("Геометрия не согласуется с заявленным размером образа; inode не интерпретируется.").ToString();
            report.AppendLine($"Размер блока {bs}; блоков {blocks}; inode {inodes}; размер inode {inodeSize}; размер ФС {blocks*bs:N0} байт; доступно {available:N0} байт.");
            if((incompat&4)!=0)report.AppendLine("Установлен флаг необходимости восстановления журнала. Журнал не воспроизводится.");
            byte[]? gd=Read((ulong)(first+1)*bs,desc);
            if(gd==null)return report.AppendLine("Дескриптор группы 0 за пределами доступных данных.").ToString();
            ulong table=U(gd,8)|(wide?(ulong)U(gd,40)<<32:0UL);
            if(table==0||table>=blocks)return report.AppendLine("Некорректный адрес таблицы inode.").ToString();
            ulong rootOffset=table*bs+(uint)inodeSize;
            byte[]? inode=Read(rootOffset,inodeSize);
            report.AppendLine($"Таблица inode: блок {table}; корневой inode: смещение {rootOffset}.");
            if(inode==null)return report.AppendLine("Корневой inode недоступен.").ToString();
            if((H(inode,0)&0xf000)!=0x4000)return report.AppendLine("Inode 2 не является каталогом.").ToString();
            uint flags=U(inode,32);
            if((flags&0x80000)==0)return report.AppendLine("Корневой inode не использует extents; карта блоков не исследована.").ToString();
            if(!extents)return report.AppendLine("Несогласованные флаги extents.").ToString();
            byte[] tree=inode.AsSpan(40,60).ToArray();
            int nodes=0,leaves=0;ulong previousEnd=0;
            var seen=new HashSet<ulong>();
            void Walk(byte[] node,int depth)
            {
                if(++nodes>256||depth>5||node.Length<12||H(node,0)!=0xf30a||H(node,6)!=depth)throw new InvalidDataException("Некорректное дерево extent.");
                int count=H(node,2),max=H(node,4);
                if(count>max||max>(node.Length-12)/12)throw new InvalidDataException("Размер extent header.");
                uint previous=0;
                for(int i=0;i<count;i++)
                {
                    int pos=12+i*12;uint logical=U(node,pos);
                    if(i>0&&logical<=previous)throw new InvalidDataException("Неупорядоченные extent.");
                    previous=logical;
                    if(depth==0)
                    {
                        ushort encoded=H(node,pos+4);uint len=encoded>32768?(uint)(encoded-32768):encoded;
                        ulong block=U(node,pos+8)|((ulong)H(node,pos+6)<<32);
                        if(len==0||block==0||block>=blocks||len>blocks-block||logical<previousEnd)throw new InvalidDataException("Недопустимый extent.");
                        previousEnd=(ulong)logical+len;
                        ulong start=block*bs,end=(block+len)*bs;
                        string state=end<=(ulong)available?"в доступном диапазоне":start>=(ulong)available?"за границей чтения":"частично доступен";
                        report.AppendLine($"Root extent: logical={logical}; block={block}; count={len}; абсолютное смещение {checked((ulong)offset+start):N0}; {state}"+(encoded>32768?"; unwritten":""));
                        if(++leaves>4096)throw new InvalidDataException("Слишком много extent.");
                    }
                    else
                    {
                        ulong block=U(node,pos+4)|((ulong)H(node,pos+8)<<32);
                        if(block==0||block>=blocks||!seen.Add(block))throw new InvalidDataException("Недопустимый индекс extent.");
                        byte[]? child=Read(block*bs,(int)bs);
                        if(child==null){report.AppendLine($"Узел extent {block} за границей чтения.");continue;}
                        Walk(child,depth-1);
                    }
                }
            }
            try{Walk(tree,H(tree,6));}catch(InvalidDataException e){report.AppendLine("Дерево extent не подтверждено: "+e.Message);}
            return report.AppendLine("Метаданные прочитаны без проверки контрольных сумм EXT4 и без восстановления журнала; содержимое файлов не подтверждено.").ToString();
        }
        finally{input.Position=original;}
    }
    internal static void SelfTest()
    {
        // Synthetic geometry matching the documented field layout, not a mountable filesystem.
        byte[] data=new byte[16*4096];
        void W(int off,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(off),value);
        void S(int off,ushort value)=>BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(off),value);
        const int sb=1024,root=2*4096+256;
        W(sb,8192);W(sb+4,32);W(sb+24,2);W(sb+32,32768);W(sb+40,8192);S(sb+56,0xef53);
        W(sb+76,1);S(sb+88,256);W(sb+92,4);W(sb+96,0x246);
        W(4096+8,2);S(root,0x41ed);W(root+32,0x80000);
        S(root+40,0xf30a);S(root+42,1);S(root+44,4);
        S(root+56,1);W(root+60,20);
        string report=Inspect(new MemoryStream(data),0,data.Length,32*4096)!;
        if(!report.Contains("EXT4")||!report.Contains("за границей чтения")||!report.Contains("block=20"))throw new Exception("EXT metadata boundary");
        if(Inspect(new MemoryStream(new byte[2048]),0,2048,2048)!=null)throw new Exception("EXT false positive");
    }
}
