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
    // Shared driver handoff for both explicit 5004 wizards. One requested
    // bind per stage, exact present instance, consent, no Loader retransmit.
    async Task<IReadOnlyList<WindowsUsbDevice>> Ensure5004WizardDriver(IReadOnlyList<WindowsUsbDevice> current,string service,string stage,Action<string> log)
    {
        if(current.Count!=1)throw new IOException("Нужен один RK3308.");
        if(StagedUsbDriver.IsActive(current[0],service))return current;
        log("5004 DRIVER HANDOFF "+stage+": "+current[0].Service+" -> "+service+"; no Loader transfer");
        if(!Ask("Для выбранного мастера нужен "+DriverLabel(service)+". Подтвердите ту же плату на том же USB-порту. Переключить драйвер? Возможен UAC. NAND не записывается."))throw new OperationCanceledException();
        if(readStopRequested)throw new OperationCanceledException();
        var fresh=await Task.Run(WindowsUsbInventory.Scan);
        if(fresh.Count!=1||!fresh[0].Instance.Equals(current[0].Instance,StringComparison.OrdinalIgnoreCase))
            throw new IOException("USB-экземпляр изменился до смены драйвера.");
        var result=await ChangeUsbDriver(fresh,service);
        log(WindowsUsbInventory.Report(result));
        return result;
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
            // Inspect the currently attached WinUSB descriptor before asking
            // about a resident Loader. Raw descriptors alone do not prove a
            // cold power cycle; the operator must confirm that independently.
            bool rawNow=false;
            if(initial.Count==1&&StagedUsbDriver.IsActive(initial[0],"WinUSB"))
            {
                rawNow=await Task.Run(()=>{
                    ReadTransportSelector.CheckNode(initial[0],WindowsUsbInventory.ScanFast());
                    using var usb=WinUsbTransport.OpenSingle(descriptorOnly:true);
                    return usb.IsMaskrom&&!usb.IsUsbPlugCandidate;
                });
                Log("NATIVE INITIAL MODE: "+(rawNow?"raw MaskROM descriptor":"possible resident Loader"));
            }
            bool resident=!rawNow&&initial.Count==1&&Ask("Продолжить чтение с работающим модифицированным OEM Loader? Выберите «Да» только если он был загружен предыдущим мастером и плата оставалась под питанием. «Нет» — холодное подключение. Запись запрещена.");
            bool useCurrentCold=rawNow&&Ask("Обнаружен исходный MaskROM по USB. Плата уже была полностью обесточена (USB, аккумулятор и внешнее питание отключены), после чего заново введена в MaskROM, и в этом подключении Loader ещё не загружался? Да — использовать текущее подключение. Нет — мастер попросит выполнить холодное подключение.");
            async Task WaitDetached()
            {
                int absent=0;
                for(int i=0;i<60;i++)
                {
                    Stop();
                    var current=await Task.Run(WindowsUsbInventory.ScanFast);
                    if(current.Count>1)throw new IOException("Несколько RK3308.");
                    absent=current.Count==0?absent+1:0;
                    if(absent>=3){Log("NATIVE PNP DETACHED; three absent snapshots.");return;}
                    status.Text="Ожидание отключения USB…";
                    await Task.Delay(500);
                }
                throw new IOException("Отключение RK3308 не подтверждено.");
            }
            async Task<IReadOnlyList<WindowsUsbDevice>> ColdNodes()
            {
                var current=await Task.Run(WindowsUsbInventory.ScanFast);
                if(current.Count>1)throw new IOException("Отключите остальные RK3308.");
                if(current.Count==1)
                {
                    if(!Ask("Полностью отключите USB, аккумулятор и внешнее питание исследованного PVCR 5004. Оставьте плату отключённой и нажмите «Да»."))throw new OperationCanceledException();
                    await WaitDetached();
                }
                if(!Ask("Подключите ту же плату в холодном MaskROM. Мастер дождётся определения Windows, применит WinUSB и передаст наш OEM Loader в RAM. Только чтение, без записи NAND. Продолжить?"))throw new OperationCanceledException();
                return await WaitNative5004Node(Log);
            }
            IReadOnlyList<WindowsUsbDevice> nodes;
            if(resident||useCurrentCold)
            {
                Log(resident?"NATIVE RESIDENT REQUEST; operator confirms continuous attachment; loader provenance unverified; zero boot uploads.":"NATIVE COLD REQUEST; operator confirms prior complete power cycle and no resident Loader.");
                nodes=await WaitNative5004Node(Log);
                if(!nodes[0].Instance.Equals(initial[0].Instance,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("USB-экземпляр изменился до начала продолжения.");
            }
            else nodes=await ColdNodes();
            Stop();
            nodes=await Ensure5004WizardDriver(nodes,"WinUSB",resident?"resident":"before boot",Log);
            async Task<bool> IsRaw(IReadOnlyList<WindowsUsbDevice> current)
            {
                if(ReadTransportSelector.Select(current)!=ReadBackend.WinUsb)throw new IOException("WinUSB не подтверждён.");
                return await Task.Run(()=>{
                    ReadTransportSelector.CheckNode(current[0],WindowsUsbInventory.ScanFast());
                    using var usb=WinUsbTransport.OpenSingle(descriptorOnly:true);
                    Log($"NATIVE DESCRIPTOR before: maskrom={usb.IsMaskrom}; usbplug={usb.IsUsbPlugCandidate}");
                    return usb.IsMaskrom&&!usb.IsUsbPlugCandidate;
                });
            }
            bool raw=await IsRaw(nodes);
            if(resident&&raw)
            {
                Log("NATIVE RESIDENT NOT CONFIRMED; offer cold path; no Loader transfer yet.");
                if(!Ask("Работающий Loader не подтверждён. Перейти к холодному подключению в этом же мастере?"))throw new OperationCanceledException();
                resident=false;nodes=await ColdNodes();
                nodes=await Ensure5004WizardDriver(nodes,"WinUSB","before boot",Log);
                raw=await IsRaw(nodes);
            }
            if(!resident&&!raw)throw new IOException("Нужен исходный MaskROM; Loader не передавался.");
            var node=nodes[0];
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
                // Prove the running OEM before Windows driver replacement.
                // This is a bounded read-only check, not another RAM transfer.
                if(StagedUsbDriver.IsActive(after[0],"Rockusb"))
                {
                    Log("NATIVE PRE-HANDOFF CLI CHECK; read-only");
                    string temp=Path.Combine(dir,"cli-handoff-temp");Directory.CreateDirectory(temp);
                    using(var cli=await OpenReadTransport(temp,ReadBackend.RockchipCli))
                    {
                        var id=await cli.Identity();Log(id.Summary());
                        string? reject=Pvcr5004FastProfile.Rejection(id,"212");
                        if(reject!=null)throw new IOException("Pre-handoff: "+reject);
                        byte[] sample=await cli.Read(0x3a888,8);
                        source.Position=0x3a888L*512;
                        byte[] reference=new byte[4096];await source.ReadExactlyAsync(reference);
                        if(!sample.AsSpan().SequenceEqual(reference))
                            throw new IOException("До смены драйвера OEM не вернул точную высокую выборку.");
                        Log("NATIVE PRE-HANDOFF CLI MATCH; USB plug and high sample confirmed.");
                    }
                }
                after=await Ensure5004WizardDriver(after,"WinUSB","after boot",Log);
            }
            else Log("NATIVE RESIDENT READ START; no Loader transfer; no write authority");
            if(ReadTransportSelector.Select(after)!=ReadBackend.WinUsb)throw new IOException("WinUSB не подтверждён после привязки.");
            bool ambiguous=await Task.Run(()=>{
                ReadTransportSelector.CheckNode(after[0],WindowsUsbInventory.ScanFast());
                using var usb=WinUsbTransport.OpenSingle(descriptorOnly:true);
                Log($"NATIVE DESCRIPTOR after: maskrom={usb.IsMaskrom}; usbplug={usb.IsUsbPlugCandidate}; bcdUSB={usb.BcdUsb:X4}; iSerial={usb.SerialIndex}");
                return usb.IsMaskrom&&!usb.IsUsbPlugCandidate;
            });
            if(ambiguous)
            {
                Log("NATIVE AMBIGUOUS DESCRIPTOR; one read-only bulk identity probe; no boot, RAM write, NAND write or reset.");
                if(!Ask("После загрузки WinUSB показывает MaskROM без признака USBplug. Выполнить один прямой запрос идентификаторов Flash по Bulk USB? Если Loader действительно остановился, запрос завершится ошибкой. Повторной загрузки и записи нет."))throw new OperationCanceledException();
            }
            using var session=await Task.Run(()=>new WinUsbReadTransport(after[0],()=>readStopRequested,probe5004:ambiguous));
            if(ambiguous)Log("NATIVE BULK IDENTITY CONFIRMED despite raw descriptor; read-only session.");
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
