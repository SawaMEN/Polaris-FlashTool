namespace PolarisFlashTool;

// A loader profile supplies a second hardware check for a reviewed recovery package.
// No profile is generated from a donor image or from USB metadata.
internal sealed record RecoveryIdentity(string Location,uint Capacity,string FlashId,string ChipInfo,LoaderCapabilities Capabilities)
{
    public string Summary()=>$"USB location: {Location}; sectors: {Capacity}\r\nFlashID: {FlashId}; ChipInfo: {ChipInfo}\r\n{Capabilities.Summary()}";
}
internal sealed record RecoveryPlan(RecoveryPackage Package,PermanentLoader Loader)
{
    public static RecoveryPlan Open(string directory,string model="PVCR 5003")
    {
        var package=RecoveryPackage.Open(directory,model);
        var loader=PermanentLoader.Open(directory,model);
        if(package.Manifest.Model!=loader.Profile.Model||
            !package.Manifest.Board.Equals(loader.Profile.Board,StringComparison.OrdinalIgnoreCase)||
            package.Manifest.CapacitySectors!=loader.Profile.CapacitySectors)
            throw new IOException("Профили прошивки и Loader не согласованы.");
        if(package.Parts.Any(p=>p.Entry.File.Equals(loader.Profile.File,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Контейнер Loader нельзя включать как RAW-раздел.");
        return new(package,loader);
    }
    public void Check(RecoveryIdentity current,RecoveryIdentity? previous=null)
    {
        if(current.Capacity!=Package.Manifest.CapacitySectors||
            !current.FlashId.Equals(Loader.Profile.FlashId,StringComparison.OrdinalIgnoreCase)||
            !current.ChipInfo.Equals(Loader.Profile.ChipInfo,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Ёмкость, FlashID или ChipInfo не соответствует проверенному профилю.");
        if(!current.Capabilities.DirectLba||!current.Capabilities.ReadLba||!current.Capabilities.First4MiB)
            throw new IOException("Loader не подтвердил Direct LBA, Read LBA и доступ к первым 4 МиБ.");
        if(previous!=null&&(current.Location!=previous.Location||current.Capacity!=previous.Capacity||
            !current.FlashId.Equals(previous.FlashId,StringComparison.OrdinalIgnoreCase)||
            !current.ChipInfo.Equals(previous.ChipInfo,StringComparison.OrdinalIgnoreCase)||
            !current.Capabilities.Raw.SequenceEqual(previous.Capabilities.Raw)))
            throw new IOException("USB-цель или режим Loader изменился; операция остановлена.");
    }
    public string Summary()=>Package.Summary()+"\r\n"+Loader.Summary()+"\r\nПлан: полный логический бэкап; запись в порядке manifest; обратное чтение и SHA256 каждого диапазона; без автоматического UL, IDB, стирания или перезагрузки.";
    public static void SelfTest()
    {
        string dir=Path.Combine(Path.GetTempPath(),"Polaris-plan-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        try
        {
            void Reject(Action a){try{a();}catch(IOException){return;}throw new Exception("Unsafe recovery plan accepted");}
            Reject(()=>Open(dir));
            byte[] data=new byte[512],boot=RockchipContainer.TestLoader();
            File.WriteAllBytes(Path.Combine(dir,"part.img"),data);File.WriteAllBytes(Path.Combine(dir,"loader.bin"),boot);
            string Hash(byte[] b)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b));
            var manifest=new RecoveryManifest(1,"PVCR 5003","TEST","TEST",512,100,"synthetic",new[]{new RecoveryEntry("part.img",0,1,Hash(data))});
            var profile=new LoaderProfile(1,"PVCR 5003","TEST","synthetic","loader.bin",Hash(boot),100,"98DA901576","524B3330303801000000000000000000");
            File.WriteAllText(Path.Combine(dir,"manifest.json"),System.Text.Json.JsonSerializer.Serialize(manifest));
            void Save(LoaderProfile p)=>File.WriteAllText(Path.Combine(dir,"loader-profile.json"),System.Text.Json.JsonSerializer.Serialize(p));
            Save(profile);var plan=Open(dir);
            var device=new RecoveryIdentity("1",100,profile.FlashId,profile.ChipInfo,new LoaderCapabilities(new byte[]{13,0,0,0,0,0,0,0}));
            plan.Check(device,device);
            Reject(()=>plan.Check(device with{Capacity=101}));
            Reject(()=>plan.Check(device with{FlashId="0102030405"}));
            Reject(()=>plan.Check(device with{ChipInfo=new string('A',32)}));
            Reject(()=>plan.Check(device with{Location="2"},device));
            Reject(()=>plan.Check(device with{Capabilities=new LoaderCapabilities(new byte[8])}));
            Save(profile with{Board="OTHER"});Reject(()=>Open(dir));
            foreach(string model in Models.Supported)
            {
                File.WriteAllText(Path.Combine(dir,"manifest.json"),System.Text.Json.JsonSerializer.Serialize(manifest with{Model=model}));
                Save(profile with{Model=model});Open(dir,model).Check(device);
                string other=Models.Supported.First(x=>x!=model);Reject(()=>Open(dir,other));
                Save(profile with{Model=other});Reject(()=>Open(dir,model));
            }
        }
        finally{Directory.Delete(dir,true);}
    }
}
