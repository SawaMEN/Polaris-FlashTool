using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    async Task RunNative5004Comparison()
    {
        if(SelectedModel()!="PVCR 5004")throw new IOException("Выберите PVCR 5004.");
        if(cliQuarantined||ramRepairWriteLock||donorWriteAttempted||readLimitExperiment!=null||writeTrial5004!=null)
            throw new IOException("Нужен новый запуск программы после полного обесточивания.");
        automaticConnection.Checked=false;
        string root=AutomaticBackupRoot();
        string? dump=await Task.Run(()=>Pvcr5004RepairReview.FindObservedDump(root));
        if(dump==null)throw new IOException("Не найден точный исходный дамп исследованного 5004.");
        var service=await FindLocalServiceFirmware("PVCR 5004")??await ChooseServiceFirmware();
        if(service==null)return;
        var candidate=await Task.Run(()=>OemReadLimitCandidate.Build(service));
        using var source=new FileStream(dump,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(source.Length!=Pvcr5004CaptureReview.Capacity*512L||
            Convert.ToHexString(await SHA256.HashDataAsync(source))!=Pvcr5004CaptureReview.ObservedHash)
            throw new IOException("Дамп изменился.");
        using var loader=new MemoryStream(candidate.Bytes,false);
        var plan=RamBootPlan.Read(loader);
        if(!plan.Sha256.Equals(OemReadLimitCandidate.CandidateSha,StringComparison.OrdinalIgnoreCase))
            throw new IOException("OEM candidate differs.");
        string dir=Path.Combine(root,"PVCR-5004-native-comparison-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string journal=Path.Combine(dir,"capture.txt");
        void Log(string value)
        {
            using var f=new FileStream(journal,FileMode.Append,FileAccess.Write,FileShare.Read);
            byte[] line=Encoding.UTF8.GetBytes(value+"\r\n");f.Write(line);f.Flush(true);
            Append(value+"\r\n");
        }
        void Stop(){if(readStopRequested)throw new OperationCanceledException();}
        stopRead.Visible=true;stopRead.Enabled=true;
        var rows=new List<Pvcr5004NativeComparison.Row>();
        bool transferStarted=false;
        try
        {
            Log("NATIVE 5004 COMPARISON; exact original reference and OEM candidate; WinUSB; no NAND mutation; one volatile boot upload; no reboot.");
            var initial=await Task.Run(WindowsUsbInventory.ScanFast);
            if(initial.Count>0)
            {
                if(initial.Count!=1)throw new IOException("Отключите остальные RK3308.");
                if(!Ask("Полностью отключите USB, аккумулятор и внешнее питание исследованного PVCR 5004. Оставьте плату отключённой и нажмите «Да»."))return;
                if((await Task.Run(WindowsUsbInventory.ScanFast)).Count!=0)throw new IOException("Отключение не подтверждено.");
            }
            if(!Ask("Подключите ту же плату в холодном MaskROM. Мастер применит WinUSB (при необходимости UAC), передаст наш OEM Loader в RAM и сравнит IMAGE/LBA с исходным дампом. Только чтение, без записи NAND. Продолжить?"))return;
            Stop();
            var nodes=await Task.Run(WindowsUsbInventory.Scan);
            if(nodes.Count!=1)throw new IOException("Нужен один RK3308.");
            if(!StagedUsbDriver.IsActive(nodes[0],"WinUSB"))
            {
                if(!Ask("Переключить драйвер текущего RK3308 на WinUSB? Для CLI-прошивки впоследствии понадобится Rockusb."))return;
                nodes=await ChangeUsbDriver(nodes,"WinUSB");
            }
            nodes=await StableUsbNodes();
            if(ReadTransportSelector.Select(nodes)!=ReadBackend.WinUsb)throw new IOException("WinUSB не подтверждён.");
            var node=nodes[0];
            await Task.Run(()=>{
                ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
                using var usb=WinUsbTransport.OpenSingle(descriptorOnly:true);
                if(!usb.IsMaskrom||usb.IsUsbPlugCandidate)throw new IOException("Нужен исходный MaskROM.");
            });
            Stop();ramRepairWriteLock=true;suspectMemory=true;autoRamAttempted=true;
            transferStarted=true;Log("NATIVE RAM TRANSFER START; "+plan.Sha256);
            await Task.Run(()=>{
                ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
                using var usb=WinUsbTransport.OpenSingle(controlOnly:true);
                MaskromBoot.Download(usb,plan,Log);
            });
            Log("NATIVE RAM TRANSFER RETURNED; no retry");
            InvalidateUsb();
            var after=await StableUsbNodes();
            if(ReadTransportSelector.Select(after)!=ReadBackend.WinUsb)
                throw new IOException("После загрузки WinUSB не подтверждён. Автоматического переключения нет.");
            using var session=await Task.Run(()=>new WinUsbReadTransport(after[0],()=>readStopRequested));
            if(session.Mode!="Loader")throw new IOException("Нативный USB plug не подтверждён.");
            var identity=await session.Identity();Log(identity.Summary());
            string? mismatch=Pvcr5004FastProfile.Rejection(identity,identity.Location);
            if(mismatch!=null)throw new IOException(mismatch);
            async Task Check()
            {
                Stop();if(!DeviceDiagnostic.Same(identity,await session.Identity()))
                    throw new IOException("Native identity changed.");
            }
            async Task<byte[]> Reference(uint lba,uint n)
            {
                source.Position=(long)lba*512;byte[] b=new byte[checked((int)n*512)];
                await source.ReadExactlyAsync(b);return b;
            }
            async Task<byte[]> Twice(uint lba,uint n)
            {
                Stop();byte[] a=await session.Read(lba,n),b=await session.Read(lba,n);
                if(a.Length!=n*512L||!a.AsSpan().SequenceEqual(b)||ReadComparison.CcSectors(a)!=0)
                    throw new IOException("Native identity sample / GPT differs.");
                return a;
            }
            foreach(uint lba in new uint[]{0,8192})
            {
                byte[] actual=await Twice(lba,64),expected=await Reference(lba,64);
                if(!actual.AsSpan().SequenceEqual(expected))throw new IOException("Native low samples differ from reference.");
            }
            var gpt=await PartitionLayout.AssessGpt(identity.Capacity,Twice);
            if(gpt.State!=GptState.Agreed||gpt.DiagnosticPartitions==null||
                !Pvcr5004CaptureReview.Matches(gpt.DiagnosticPartitions))
                throw new IOException("Native GPT differs from original.");
            await Check();Log("NATIVE IDENTITY AND BOTH GPT MATCH; read-only");
            int total=Pvcr5004NativeComparison.Plan.Count;
            await Pvcr5004NativeComparison.Compare(Reference,session.Read,Check,()=>readStopRequested,row=>{
                rows.Add(row);Log(JsonSerializer.Serialize(row));
                ReportRead((uint)rows.Count,(uint)total,"диапазонов");
            });
            Log($"NATIVE COMPARISON COMPLETE; {rows.Count}/{total} ranges; reference matches {rows.Count(x=>x.ReferenceMatch)}; method disagreements {rows.Count(x=>!x.MethodsAgree)}; unstable {rows.Count(x=>!x.ImageRepeat||!x.LbaRepeat)}; no write authority.");
            SetOutcome("Нативная проверка завершена. Отправьте capture.txt.");
        }
        catch(Exception e)
        {
            Log("NATIVE COMPARISON STOPPED; "+e.Message+"; no automatic retry, no NAND write");throw;
        }
        finally
        {
            stopRead.Enabled=false;InvalidateUsb();confirmed.Checked=false;
            File.WriteAllText(Path.Combine(dir,"results.json"),JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));
            Append("Отчёт: "+journal+"\r\n"+(transferStarted?"Для новой загрузки нужен холодный MaskROM. ":"")+"Для CLI-мастера записи выберите Rockusb. Автоматической перезагрузки нет.\r\n");
            ShowJournal(true);
        }
    }
}
