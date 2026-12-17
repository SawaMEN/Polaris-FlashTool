namespace PolarisFlashTool;

internal sealed partial class MainWindow
{
    FlowLayoutPanel? recovery5004Card, donorFlashCard, nativeDonorCard, donorToolsCard, compatibleRestoreCard;
    Label? recoveryNote, recoveryChecks;
    Button? guidedRestoreAction, restartRecoveryAction, point5004Action, retry5004Action, emergency5004Action;
    Button? serviceForModelAction, recoveryDetailsAction;
    bool showAdvancedRecovery;

    bool HasRecoveryPackage(string? model)
    {
        if(model==null)return false;
        string directory=Models.DirectoryFor(assets.Firmware,model);
        return File.Exists(Path.Combine(directory,"manifest.json"))&&File.Exists(Path.Combine(directory,"loader-profile.json"));
    }

    void BuildRecoveryPage(FlowLayoutPanel page)
    {
        var startCard=Card(page,"Мастер восстановления");
        startCard.BackColor=Spotlight;
        recoveryNote=TextLabel("",11,false,Ink);
        recoveryChecks=TextLabel("",10,false,Muted);
        startCard.Controls.Add(recoveryNote);
        startCard.Controls.Add(recoveryChecks);
        var startActions=CardActions(startCard);
        guidedRestoreAction=Primary("Простое восстановление",RunSimpleRestore);
        startActions.Controls.Add(guidedRestoreAction);
        restartRecoveryAction=Primary("Перезапустить для восстановления",RestartForRecovery);
        startActions.Controls.Add(restartRecoveryAction);

        var service=CardActions(Card(page,"Штатное обновление через USB",
            "Для пылесоса, который загружается. Мастер подберёт сервисный IMG и подготовит флешку FAT32."));
        serviceForModelAction=ForModel(Explain(Make("Подготовить USB для выбранной модели",PrepareServiceFirmwareForSelection),
            "Использует модель, выбранную сверху. Файл скачивается при необходимости."));
        service.Controls.Add(serviceForModelAction);
        service.Controls.Add(Explain(Make("Выбрать сервисную модель",PrepareServiceFirmwareAutomatically),
            "Все 10 сервисных моделей, включая 5002, 6002 и G2."));

        var advanced=CardActions(Card(page,"Расширенные операции",
            "Точечный ремонт, ручной выбор разделов, проверка совместимости и экспериментальная запись."));
        recoveryDetailsAction=StyledButton("Показать операции");
        recoveryDetailsAction.Click+=(_,_)=>ToggleAdvancedRecovery();
        buttons.Add(recoveryDetailsAction);
        advanced.Controls.Add(recoveryDetailsAction);

        recovery5004Card=Card(page,"Запись памяти PVCR 5004",
            "Аварийная запись позволяет выбрать все разделы и заранее разрешить продолжение при расхождении обратного чтения.");
        var actions5004=CardActions(recovery5004Card);
        point5004Action=Explain(Make("Точечный ремонт boot/home",Run5004RepairTrial),"Исправляет известные повреждённые диапазоны исходной платы.");
        actions5004.Controls.Add(point5004Action);
        retry5004Action=Explain(Make("Повторное восстановление",()=>Run5004RepairTrialCore(null,retry:true)),
            "Использует шесть проверенных диапазонов и исходный дамп после конкретного отказа.");
        actions5004.Controls.Add(retry5004Action);
        emergency5004Action=Destructive("Аварийная прошивка разделов",Run5004Emergency);
        actions5004.Controls.Add(emergency5004Action);

        donorFlashCard=Card(page,"Комплект PVCR 6001 для 5001",
            "Мастер простого восстановления использует принудительный сценарий Rockusb при известном ограничении чтения. Возможна смена имени Wi-Fi и настроек.");
        donorFlashCard.Controls.Add(donorAvailability);
        CardActions(donorFlashCard).Controls.Add(ForModel(Make("Проверить комплект 6001",Review6001For5001)));

        nativeDonorCard=Card(page,"Экспериментальная запись через WinUSB","Подготовьте временный Loader в разделе подключения.");
        nativeDonorAction=Destructive("Прошить 6001 через WinUSB",NativeDonor6001To5001);
        CardActions(nativeDonorCard).Controls.Add(nativeDonorAction);

        donorToolsCard=Card(page,"Запись PVCR 5001 через Rockusb");
        var donor=CardActions(donorToolsCard);
        pilotDonorAction=DeviceButton("Пробная запись misc (128 КиБ)",PilotDonor6001Misc,ReadBackend.RockchipCli,recheck:false);
        donor.Controls.Add(pilotDonorAction);
        donor.Controls.Add(DeviceButton("Строгая запись 8 разделов (WLX)",FlashDonor6001To5001,ReadBackend.RockchipCli,recheck:false));

        compatibleRestoreCard=Card(page,"Проверенные пакеты восстановления");
        compatibleRestoreCard.Controls.Add(modelStatus);
        var alternatives=CardActions(compatibleRestoreCard);
        alternatives.Controls.Add(DeviceButton("Проверить совместимость",CheckCompatibility));
        alternatives.Controls.Add(ForRecovery(DeviceButton("Восстановить из пакета",()=>RecoverCore(true),recheck:false)));
        alternatives.Controls.Add(ForRecovery(DeviceButton("Восстановить отдельный раздел",()=>RecoverCore(true,true),recheck:false)));
    }

    void ToggleAdvancedRecovery()
    {
        if(busy||modelSelect.SelectedItem==null)return;
        showAdvancedRecovery=!showAdvancedRecovery;
        RefreshActionState();
        if(showAdvancedRecovery&&activePage==WorkPage.Recovery)
        {
            var first=new[]{recovery5004Card,donorFlashCard,compatibleRestoreCard}.FirstOrDefault(card=>card?.Visible==true);
            if(first?.Parent?.Parent is Panel viewport)viewport.ScrollControlIntoView(first);
        }
    }

    void RefreshRecoveryOptions(string? model,bool canStart,bool guidedAvailable,bool locked)
    {
        if(recoveryNote==null)return;
        bool is5001=model=="PVCR 5001",is5004=model=="PVCR 5004";
        bool is6001=model=="PVCR 6001";
        bool canGuide=is5001||is5004||is6001||HasRecoveryPackage(model);
        bool restart=CanReopenRecovery;
        recoveryNote.Text=model==null?"Выберите модель сверху. Для 5001 и 5004 доступны готовые сценарии восстановления.":
            is6001?"Мастер проверит сохранённую копию 6001, предложит переустановку донора или штатный USB. Для записи требуется подтверждённый Loader.":
            locked?(restart?"Для перехода от чтения к записи нужен новый сеанс подключения.":"Откройте журнал текущего сеанса перед новой операцией."):
            is5004?"Мастер восстановит rootfs, recovery и home. Подготовьте первоначальный полный дамп этой платы.":
            is5001?"Мастер настроит подключение и после проверки памяти скачает комплект 6001. Имя Wi-Fi и настройки могут измениться.":
            canGuide?"Мастер проверит локальный пакет и снимет копию перед записью.":"Для этой модели доступна подготовка штатного USB. В расширенных операциях можно проверить совместимость пакета.";
        recoveryChecks!.Text=is6001?"Для анализа используется сохранённая копия; до записи мастер проверит плату и снимет свежую копию за один проход.":is5001?"При необходимости мастер попросит переподключить плату для проверки второго Loader. Перед записью появится план операции.":
            is5004?"До записи мастер сверит источник, плату и GPT, проверит boot и сохранит копию за один проход.":
            "До записи мастер сверит пакет с платой и сохранит двойную копию.";
        recoveryChecks.Visible=canGuide&&(!locked||is6001);
        guidedRestoreAction!.Visible=canGuide&&!restart;
        guidedRestoreAction.Text=is6001?"Подготовить восстановление":"Простое восстановление";
        guidedRestoreAction.AccessibleName=guidedRestoreAction.Text;
        guidedRestoreAction.Enabled=is6001?!busy:canGuide&&guidedAvailable;
        restartRecoveryAction!.Visible=restart;
        restartRecoveryAction.Enabled=!busy&&restart;
        serviceForModelAction!.Visible=model!=null;

        recoveryDetailsAction!.Enabled=!busy&&model!=null;
        recoveryDetailsAction.Text=showAdvancedRecovery?"Скрыть операции":"Показать операции";
        recoveryDetailsAction.AccessibleName=recoveryDetailsAction.Text;
        recovery5004Card!.Visible=showAdvancedRecovery&&is5004;
        donorFlashCard!.Visible=showAdvancedRecovery&&is5001;
        nativeDonorCard!.Visible=showAdvancedRecovery&&is5001;
        donorToolsCard!.Visible=showAdvancedRecovery&&is5001;
        compatibleRestoreCard!.Visible=showAdvancedRecovery&&model!=null&&!is5004;
        point5004Action!.Enabled=canStart&&is5004;
        retry5004Action!.Enabled=canStart&&is5004;
        emergency5004Action!.Enabled=canStart&&is5004;
    }
}
