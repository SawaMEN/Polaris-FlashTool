using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace PolarisFlashTool;
internal sealed partial class MainWindow
{
    // A Loader can re-enumerate with the same VID/PID but a different
    // PnP instance and driver. Wait for a single stable present node, even
    // if Windows has not bound the requested driver yet.
    async Task<IReadOnlyList<WindowsUsbDevice>> WaitNative5004Node(Action<string> log)
    {
        string? previous=null;int stable=0;
        for(int i=0;i<60;i++)
        {
            if(readStopRequested)throw new OperationCanceledException();
            var nodes=await Task.Run(WindowsUsbInventory.ScanFast);
            if(nodes.Count>1)throw new IOException("Несколько RK3308; выбор цели запрещён.");
            string key=NodeKey(nodes);
            if(key!=previous)
            {
                log("NATIVE PNP: "+nodes.Count+" node(s); "+(nodes.Count==1?
                    "service="+nodes[0].Service+"; ready="+nodes[0].Ready+"; problem="+(nodes[0].Problem?.ToString()??"none"):"waiting"));
                stable=0;previous=key;
            }
            if(nodes.Count==1&&++stable>=3)
            {
                var detailed=await Task.Run(WindowsUsbInventory.Scan);
                if(detailed.Count==1&&NodeKey(detailed)==key){log(WindowsUsbInventory.Report(detailed));return detailed;}
                stable=0;
            }
            status.Text="Ожидание RK3308 / Windows PnP…";
            await Task.Delay(500);
        }
        throw new IOException("Windows не обнаружила один стабильный RK3308. Проверьте кабель, питание и диспетчер устройств.");
    }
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
            if(initial.Count>1)throw new IOException("Отключите остальные RK3308.");
            bool resident=initial.Count==1&&Ask("Продолжить только если сейчас работает модифицированный OEM Loader (расширенный лимит), загруженный предыдущим мастером WinUSB, и плата оставалась под питанием. Если ранее загружался обычный 2.11.143, появился 0xCC после 32 МиБ или Loader неизвестен — нажмите «Нет» для холодного подключения. Да — только чтение с работающим USB plug; происхождение Loader не доказано. Записи NAND нет.");
            IReadOnlyList<WindowsUsbDevice> nodes;
            if(resident)
            {
                Log("NATIVE RESIDENT REQUEST; operator confirms continuous attachment; loader provenance unverified; zero boot uploads.");
                nodes=await WaitNative5004Node(Log);
                if(!nodes[0].Instance.Equals(initial[0].Instance,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("USB-экземпляр изменился до начала продолжения.");
            }
            else
            {
                if(initial.Count==1)
                {
                    if(!Ask("Полностью отключите USB, аккумулятор и внешнее питание исследованного PVCR 5004. Оставьте плату отключённой и нажмите «Да»."))return;
                    if((await Task.Run(WindowsUsbInventory.ScanFast)).Count!=0)throw new IOException("Отключение не подтверждено.");
                }
                if(!Ask("Подключите ту же плату в холодном MaskROM. Мастер дождётся определения Windows, применит WinUSB и передаст наш OEM Loader в RAM. Только чтение, без записи NAND. Продолжить?"))return;
                nodes=await WaitNative5004Node(Log);
            }
            Stop();
            async Task<IReadOnlyList<WindowsUsbDevice>> EnsureWinUsb(IReadOnlyList<WindowsUsbDevice> current,string stage)
            {
                if(current.Count!=1)throw new IOException("Нужен один RK3308.");
                if(StagedUsbDriver.IsActive(current[0],"WinUSB"))return current;
                Log("NATIVE DRIVER HANDOFF "+stage+": "+current[0].Service+" -> WinUSB; no Loader transfer");
                if(!Ask("Windows сейчас использует "+(string.IsNullOrEmpty(current[0].Service)?"неопределённый драйвер":current[0].Service)+". Подтвердите, что это та же плата на том же USB-порту. Привязать WinUSB к этому единственному RK3308? Возможен UAC. Повторной загрузки Loader не будет."))throw new OperationCanceledException();
                Stop();
                var fresh=await Task.Run(WindowsUsbInventory.Scan);
                if(fresh.Count!=1||!fresh[0].Instance.Equals(current[0].Instance,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("USB-экземпляр изменился до смены драйвера.");
                var result=await ChangeUsbDriver(fresh,"WinUSB");
                Log(WindowsUsbInventory.Report(result));
                return result;
            }
            nodes=await EnsureWinUsb(nodes,resident?"resident":"before boot");
            if(ReadTransportSelector.Select(nodes)!=ReadBackend.WinUsb)throw new IOException("WinUSB не подтверждён.");
            var node=nodes[0];
            await Task.Run(()=>{
                ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
                using var usb=WinUsbTransport.OpenSingle(descriptorOnly:true);
                Log($"NATIVE DESCRIPTOR before: maskrom={usb.IsMaskrom}; usbplug={usb.IsUsbPlugCandidate}");
                if(resident)
                {
                    if(usb.IsMaskrom&&!usb.IsUsbPlugCandidate)throw new IOException("Работающий Loader не подтверждён. Не загружаем его повторно; для новой попытки выберите холодное подключение.");
                }
                else if(!usb.IsMaskrom||usb.IsUsbPlugCandidate)throw new IOException("Нужен исходный MaskROM.");
            });
            Stop();ramRepairWriteLock=true;suspectMemory=true;autoRamAttempted=true;
            IReadOnlyList<WindowsUsbDevice> after=nodes;
            if(!resident)
            {
                transferStarted=true;Log("NATIVE RAM TRANSFER START; "+plan.Sha256);
                await Task.Run(()=>{
                    ReadTransportSelector.CheckNode(node,WindowsUsbInventory.ScanFast());
                    using var usb=WinUsbTransport.OpenSingle(controlOnly:true);
                    MaskromBoot.Download(usb,plan,Log);
                });
                Log("NATIVE RAM TRANSFER RETURNED; no retry");
                InvalidateUsb();
                after=await WaitNative5004Node(Log);
                Log("NATIVE PNP AFTER BOOT: instance "+(after[0].Instance.Equals(node.Instance,StringComparison.OrdinalIgnoreCase)?"unchanged":"changed")+"; driver="+after[0].Service);
                after=await EnsureWinUsb(after,"after boot");
            }
            else Log("NATIVE RESIDENT READ START; no Loader transfer; no write authority");
            if(ReadTransportSelector.Select(after)!=ReadBackend.WinUsb)throw new IOException("WinUSB не подтверждён после привязки.");
            await Task.Run(()=>{
                ReadTransportSelector.CheckNode(after[0],WindowsUsbInventory.ScanFast());
                using var usb=WinUsbTransport.OpenSingle(descriptorOnly:true);
                Log($"NATIVE DESCRIPTOR after: maskrom={usb.IsMaskrom}; usbplug={usb.IsUsbPlugCandidate}");
                if(usb.IsMaskrom&&!usb.IsUsbPlugCandidate)
                    throw new IOException("USB plug после загрузки/смены драйвера не подтверждён. Повторной передачи нет.");
            });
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
            // A stock 2.11.143 can pass both low samples but returns CC
            // above 32 MiB. Check the known home patch first, not a long scan.
            byte[] high=await session.Read(0x3a888,8);
            byte[] highRef=await Reference(0x3a888,8);
            Log("NATIVE HIGH SAMPLE: actual "+DeviceDiagnostic.Digest(high)+"; reference "+DeviceDiagnostic.Digest(highRef)+"; CC "+ReadComparison.CcSectors(high));
            if(!high.AsSpan().SequenceEqual(highRef))
                throw new IOException("Высокая выборка home не совпала. Возможно, работает исходный Loader с лимитом 32 МиБ. Для нового теста нужен холодный MaskROM и модифицированный OEM. Повторной загрузки в этом сеансе нет.");
            await Check();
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
            Append("Отчёт: "+journal+"\r\n"+(transferStarted?"Для новой загрузки нужен холодный MaskROM; для чтения можно продолжить с работающим USB plug после нового запуска программы. ":"")+"Для CLI-мастера записи выберите Rockusb. Автоматической перезагрузки нет.\r\n");
            ShowJournal(true);
        }
    }
}
