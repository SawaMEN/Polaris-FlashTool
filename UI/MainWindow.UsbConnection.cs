using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    string[] Target(params string[] args)=>location==null?throw new IOException("Сначала найдите USB."):new[]{"-s",location}.Concat(args).ToArray();
    async Task<string> Run(string[] args,bool check=true,bool quietSuccess=false,string? writeName=null)
    {
        if(cliQuarantined)throw new IOException("Предыдущий процесс CLI не подтвердил завершение. Закройте программу, проверьте USB и процессы Rockchip.");
        readLimitExperiment?.Check(args);
        writeTrial5004?.Check(args);
        var timeout=OperationLimits.ForCommand(args);
        var psi=new ProcessStartInfo(assets.Cli){WorkingDirectory=Path.GetDirectoryName(assets.Cli)!,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
        foreach(var a in args)psi.ArgumentList.Add(a);
        string command="> "+string.Join(" ",args)+"\r\n";
        if(!quietSuccess)Append(command);
        using var p=new Process{StartInfo=psi};
        var output=new BoundedOutput();
        IProgress<int>? writing=writeName==null?null:new Progress<int>(percent=>{
            if(readStopRequested||!busy)return;
            operationProgress.Style=ProgressBarStyle.Continuous;
            operationProgress.Value=percent;
            status.Text=$"Запись {writeName} · {percent}%";
        });
        void Line(object sender,DataReceivedEventArgs e)
        {
            output.Add(e.Data);
            if(writing!=null&&DonorCliWrite.Progress(e.Data) is int percent)writing.Report(percent);
        }
        p.OutputDataReceived+=Line;p.ErrorDataReceived+=Line;
        if(!p.Start())throw new IOException("CLI не запущен.");
        p.BeginOutputReadLine();p.BeginErrorReadLine();
        var exited=p.WaitForExitAsync();
        try{await exited.WaitAsync(timeout);}
        catch(TimeoutException)
        {
            InvalidateUsb();confirmed.Checked=false;
            if(quietSuccess)Append(command);
            Append($"Таймаут CLI ({timeout.TotalSeconds:F0} сек.). Автоматического повтора нет.\r\n");
            try
            {
                if(!p.HasExited)p.Kill(entireProcessTree:true);
                await exited.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch{cliQuarantined=true;}
            Append(output.Snapshot().Text+"\r\n");
            throw new IOException("CLI превысил таймаут. Результат операции неизвестен; не перезагружайте устройство после незавершённой записи.");
        }
        var snapshot=output.Snapshot();string result=snapshot.Text;
        bool failed=check&&(p.ExitCode!=0||Regex.IsMatch(result,@"(?im)\b(fail(?:ed|ure)?|error|unsuccessful|invalid|not found|no devices?)\b|\bno rockusb\b"));
        if(!quietSuccess||failed||snapshot.Overflow)
            Append((quietSuccess?command:"")+result+"\r\nExitCode: "+p.ExitCode+"\r\n");
        if(snapshot.Overflow){InvalidateUsb();confirmed.Checked=false;throw new IOException("CLI превысил лимит вывода. Результат не подтверждён. Повтор записи запрещён.");}
        if(failed)
        {
            InvalidateUsb();confirmed.Checked=false;throw new IOException($"CLI: {string.Join(" ",args.Take(args.Length>2&&args[0]=="-s"?3:1))}, код {p.ExitCode}. Продолжение остановлено; автоматического повтора нет.");
        }
        return result;
    }
    async Task Identify(bool invalidate=true,bool quiet=false)
    {
        if(invalidate)InvalidateUsb();
        string output=await Run(new[]{"ld"},quietSuccess:quiet);
        var devices=Regex.Matches(output,@"(?im)^\s*DevNo\s*=.*$").Cast<Match>().Select(x=>x.Value).ToArray();
        if(devices.Length!=1)throw new IOException("Нужен ровно один Rockchip с распознаваемой строкой DevNo.");
        string d=devices[0];
        if(!Regex.IsMatch(d,@"(?i)Vid\s*=\s*(?:0x)?2207\b")||!Regex.IsMatch(d,@"(?i)Pid\s*=\s*(?:0x)?330e\b")||!Regex.IsMatch(d,@"(?i)\b(Maskrom|Loader)\b"))throw new IOException("Не подтверждён RK3308 2207:330E.");
        var m=Regex.Match(d,@"(?i)LocationID\s*=\s*(\S+)");
        if(!m.Success)throw new IOException("Нет LocationID; безопасный выбор невозможен.");
        location=m.Groups[1].Value.TrimEnd(',');usbMode=Regex.IsMatch(d,@"(?i)\bMaskrom\b")?"MaskROM":"Loader";cliUsbPlugCandidate=CliBootState.IsUsbPlugCandidate(d);
        cliOriginalMaskrom=CliBootState.IsOriginalMaskrom(d);
        if(!quiet){usbStatus.Text="USB: RK3308 / "+usbMode+(cliUsbPlugCandidate?" (USB plug, требуется проверка)":"");Append("Цель: "+d.Trim()+"\r\n");}
    }
    async Task<IReadTransport> OpenReadTransport(string temp,ReadBackend? required=null,bool allowWrite=false,bool allowRamPatch=false)
    {
        if(allowWrite&&ramRepairWriteLock)throw new IOException("Запись запрещена после экспериментальной RAM-модификации.");
        if(allowWrite&&suspectMemory)throw new IOException("Запись запрещена: обнаружен подозрительный заполнитель памяти.");
        if(allowWrite&&allowRamPatch)throw new IOException("Flash write and RAM patch sessions must remain separate.");
        // Only Instance, Service and Ready are needed for transport binding.
        var devices=await Task.Run(WindowsUsbInventory.ScanFast);
        var backend=ReadTransportSelector.Select(devices);
         if(required.HasValue&&required.Value!=backend)throw new IOException("Выбранный транспорт не соответствует установленному драйверу.");
        var node=devices[0];
        Append("Транспорт зафиксирован: "+backend+". Автоматического переключения нет.\r\n");
        if(backend!=ReadBackend.RockchipCli)
            return await Task.Run(()=>new WinUsbReadTransport(node,()=>readStopRequested,allowWrite,backend==ReadBackend.LibUsb?LibUsbPath:"",allowRamPatch));
        if(allowRamPatch)throw new IOException("RAM repair requires WinUSB/libusb. The program must switch the current device driver before opening this session.");
        await Identify();
        string mode=usbMode??throw new IOException("Не определён режим.");
        bool plug=cliUsbPlugCandidate;
        if(allowWrite&&!CliBootState.CanWrite(mode,plug))throw new IOException("Запись в режиме MaskROM/USB plug запрещена.");
        string loc=location??throw new IOException("Нет LocationID.");
        string rawMode=mode;
        int index=0;RecoveryIdentity? first=null;
        int readsSinceIdentity=0;long lastIdentity=0;
        long bytesRead=0,rangeCount=0,identityCount=0;
        var sessionTimer=Stopwatch.StartNew();
        async Task CheckNode()=>ReadTransportSelector.CheckNode(node,await Task.Run(WindowsUsbInventory.ScanFast));
        async Task CheckTarget()
        {
            await CheckNode();await Identify(invalidate:false,quiet:!allowWrite);await CheckNode();
            if(location!=loc||usbMode!=rawMode||cliUsbPlugCandidate!=plug||!CliBootState.CanRead(usbMode,cliUsbPlugCandidate))
                {Append($"USB-цель изменилась: LocationID={location}, Mode={usbMode}, USB plug={cliUsbPlugCandidate}.\r\n");throw new IOException("USB-цель или режим изменились. Чтение остановлено.");}
        }
        async Task<RecoveryIdentity> Identity()
        {
            await CheckTarget();
            var current=await ReadRecoveryIdentity(allowUsbPlug:!allowWrite,alreadyIdentified:true,quiet:!allowWrite);
            if(allowWrite&&(!CliBootState.CanWrite(usbMode,cliUsbPlugCandidate)||!DeviceDiagnostic.HasFullAddressing(current)))throw new IOException("Режим записи или обязательные флаги не подтверждены.");
            if(!DeviceDiagnostic.CanRead(current))throw new IOException("Direct LBA не заявлен.");
            await CheckNode();
            if(current.Location!=loc||(first!=null&&!DeviceDiagnostic.Same(first,current)))
            {
                Append("USB identity mismatch. Previous:\r\n"+(first?.Summary()??loc)+"\r\nCurrent:\r\n"+current.Summary()+"\r\n");
                throw new IOException("USB-цель или аппаратный профиль изменились в течение сеанса.");
            }
            first=current;readsSinceIdentity=0;lastIdentity=Environment.TickCount64;identityCount++;return current;
        }
        async Task<byte[]> ReadRange(uint lba,uint sectors)
        {
            if(readStopRequested)throw new OperationCanceledException();
            if(sectors==0||sectors>65536)throw new IOException("Диапазон чтения превышает лимит.");
            // Read-only sessions check the same PnP node, location and mode on every
            // command. Expensive flash identity is refreshed at bounded intervals.
            RecoveryIdentity current;
            if(allowWrite||CliReadProbePolicy.NeedsFull(first!=null,readsSinceIdentity,Environment.TickCount64-lastIdentity))
                current=await Identity();
            else {await CheckTarget();current=first!;}
            liveCapacity=current.Capacity;
            if((ulong)lba+sectors>current.Capacity)throw new IOException("Диапазон вне Flash.");
            string path=Path.Combine(temp,$"range-{index++}.img");
            await ReadRaw(lba,sectors,path,durable:allowWrite,quiet:!allowWrite);
            if(allowWrite)await Identity();
            else {await CheckTarget();readsSinceIdentity++;}
            byte[] bytes=await File.ReadAllBytesAsync(path);
            if(bytes.LongLength!=(long)sectors*512)throw new IOException("Размер временного файла изменился.");
            File.Delete(path);bytesRead+=bytes.LongLength;rangeCount++;
            return bytes;
        }
        await CheckNode();
        async Task WriteRange(uint lba,byte[] data)
        {
            if(!allowWrite||data.Length==0||data.Length%512!=0||data.Length/512>32768)throw new IOException("Запись CLI запрещена или размер неверен.");
            var current=await Identity();uint sectors=(uint)(data.Length/512);
            if((ulong)lba+sectors>current.Capacity)throw new IOException("Диапазон записи не подтверждён.");
            string path=Path.Combine(temp,$"write-{index++}.img");
            using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){await file.WriteAsync(data);file.Flush(true);}
            using(var source=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                await Identity();LiveRange(lba,sectors);
                await Run(Target("wl",N(lba),path));
                await Identity();
            }
            File.Delete(path);
        }
        if(plug)
        {
            // Promote only the read-session contract, not the USB descriptor or write authority.
            var candidate=await Identity();
            if(!DeviceDiagnostic.CanRead(candidate))throw new IOException("USB plug не заявил Direct LBA.");
            mode="Loader";
            Append("USB plug: Direct LBA доступен для проверки чтения.\r\n");
        }
        return new CliReadTransport(mode,Identity,ReadRange,allowWrite?WriteRange:null,()=>{
            if(rangeCount==0&&identityCount==0)return;
            double seconds=Math.Max(0.001,sessionTimer.Elapsed.TotalSeconds);
            Append($"CLI-сеанс: {rangeCount:N0} диапазонов, {bytesRead/1048576.0:F1} МиБ, {identityCount:N0} полных проверок Flash, {seconds:F1} с; средняя скорость сеанса {bytesRead/1048576.0/seconds:F2} МиБ/с.\r\n");
        });
    }
}
