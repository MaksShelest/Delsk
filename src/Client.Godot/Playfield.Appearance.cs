using Godot;
using Simulation.Hosting;
using System.Text.Json;

public partial class Playfield
{
    private AppearancePreferences _appearance=new();
    private AcceptDialog? _appearanceDialog;
    private const string AppearancePath="user://appearance.json";
    private void InitializeAppearance()
    {
        try
        {
            if(Godot.FileAccess.FileExists(AppearancePath))
                _appearance=(JsonSerializer.Deserialize<AppearancePreferences>(Godot.FileAccess.GetFileAsString(AppearancePath))??new()).Normalize();
        }
        catch(Exception error) when(error is JsonException or ArgumentException or InvalidOperationException)
        {GD.PushWarning("Appearance settings reset: "+error.Message);_appearance=new();}
        WorldSkins.Configure(_appearance);
        _appearance=WorldSkins.Preferences;
    }
    private void SaveAppearance()
    {
        _appearance=_appearance.Normalize();WorldSkins.Configure(_appearance);
        _appearance=WorldSkins.Preferences;
        try
        {
            string path=ProjectSettings.GlobalizePath(AppearancePath),temp=path+".tmp";
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllText(temp,JsonSerializer.Serialize(_appearance));System.IO.File.Move(temp,path,true);
        }
        catch(Exception error) when(error is System.IO.IOException or UnauthorizedAccessException)
        {_feedback=L("Не удалось сохранить оформление.","Could not save appearance.");GD.PushWarning(error.Message);}
        if(_session is not null)Refresh();
    }
    private static void StyleGameWindow(AcceptDialog dialog)
    {
        dialog.AddThemeColorOverride("title_color",new Color("26372e"));
        var image=GD.Load<Texture2D>("res://tablets_v1/assets/icons/close.svg").GetImage();
        image.Resize(32,32,Image.Interpolation.Lanczos);
        var close=ImageTexture.CreateFromImage(image);
        dialog.AddThemeIconOverride("close",close);
        dialog.AddThemeIconOverride("close_pressed",close);
    }
    private void OpenAppearanceSettings()
    {
        if(_appearanceDialog is not null){UiSafeArea.Popup(_appearanceDialog,this,new(820,690));return;}
        var dialog=new AcceptDialog {Name="AppearanceSettings",Title=L("Оформление и персонажи","Appearance and characters"),Size=new(820,690),MinSize=Vector2I.Zero,Theme=(Theme)TabletDesign.Theme.Duplicate(true)};
        var arrow=GD.Load<Texture2D>("res://tablets_v1/assets/icons/down.svg").GetImage();arrow.Resize(18,18,Image.Interpolation.Lanczos);
        dialog.Theme.SetIcon("arrow","OptionButton",ImageTexture.CreateFromImage(arrow));
        dialog.AddThemeStyleboxOverride("panel",TabletDesign.Card());
        dialog.AddThemeStyleboxOverride("embedded_border",TabletDesign.Box("f7f3e8",18,16));
        StyleGameWindow(dialog);
        _appearanceDialog=dialog;
        var scroll=new ScrollContainer {HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};dialog.AddChild(scroll);
        var column=new VBoxContainer {SizeFlagsHorizontal=SizeFlags.ExpandFill};scroll.AddChild(column);
        column.AddChild(TabletDesign.Heading(L("Выберите оформление","Choose your look"),26));
        column.AddChild(new Label {Text=L("Оформление мира","World appearance")});
        var pack=new OptionButton {Name="VisualPack",Disabled=!WorldSkins.HasRefresh};
        pack.AddItem(L("Текущее","Current"));
        if(WorldSkins.HasRefresh)pack.AddItem(L("Мультяшное 1.0","Cartoon 1.0"));
        if(WorldSkins.HasCartoon2)pack.AddItem(L("Мультяшное 2.0","Cartoon 2.0"));
        column.AddChild(pack);
        var worldSet=new Button {Name="WorldSkinSet",FocusMode=FocusModeEnum.None};column.AddChild(worldSet);
        var peopleSet=new Button {Name="PeopleSkinSet",FocusMode=FocusModeEnum.None};column.AddChild(peopleSet);
        var row=new TabletColumns{Breakpoint=660};column.AddChild(row);
        var type=new OptionButton {Name="ModelType",SizeFlagsHorizontal=SizeFlags.ExpandFill};row.AddChild(type);
        string[] keys=[];
        var changeModel=new Button {Name="ChangeBuildingSkin",FocusMode=FocusModeEnum.None};row.AddChild(changeModel);
        var who=new OptionButton {Name="AppearanceActor"};column.AddChild(who);
        long human=_session is null?1:_human.Value;
        var ids=_session is null?new[]{human}:_scenario.Participants.Select(p=>p.Id).Order().ToArray();
        foreach(long id in ids)who.AddItem(id==human?L("Ваш персонаж","Your character"):L("Участник #","Participant #")+id+" · "+WorldSkins.ActorName(id,_language));
        int humanSlot=Array.IndexOf(ids,human);who.Select(Math.Max(0,humanSlot));
        var profileRow=new TabletColumns{Breakpoint=660};column.AddChild(profileRow);
        var profile=new OptionButton {Name="CharacterSkin",SizeFlagsHorizontal=SizeFlags.ExpandFill};profileRow.AddChild(profile);
        for(int i=0;i<AppearanceCatalog.People.Length;i++)profile.AddItem(AppearanceCatalog.Name(i,_language));
        var next=new Button {Name="NextCharacterSkin",Text=L("Следующий образ ›","Next look ›"),FocusMode=FocusModeEnum.None};profileRow.AddChild(next);
        var previews=new TabletColumns{Breakpoint=660};column.AddChild(previews);var buildingPreview=new SkinPreview();var personPreview=new SkinPreview();previews.AddChild(buildingPreview);previews.AddChild(personPreview);
        column.AddChild(new Label {Text=L("Выбор применяется сразу и сохраняется для следующих запусков.","Applied immediately and kept for your next launch."),AutowrapMode=TextServer.AutowrapMode.WordSmart});
        string SetName(string set)=>set==AppearancePreferences.Cozy?L("Дополнительный","Additional"):L("Основной","Primary");
        void Update()
        {
            bool active=WorldSkins.Look!=null;
            pack.Select(WorldSkins.Nature!=null?2:active?1:0);
            worldSet.Visible=peopleSet.Visible=changeModel.Visible=!active;
            worldSet.Text=L("Здания, природа и техника: ","Buildings, nature and vehicles: ")+SetName(_appearance.WorldSet);
            peopleSet.Text=L("Набор персонажей: ","Character set: ")+SetName(_appearance.PeopleSet);
            var previewKeys=WorldSkins.Look?.PreviewKeys ?? AppearancePreferences.ModelKeys;
            if(keys!=previewKeys)
            {
                string? previous=type.Selected>=0?keys.ElementAtOrDefault(type.Selected):null;
                keys=previewKeys;
                type.Clear();
                foreach(string model in keys)type.AddItem(ModelTitle(model));
                type.Select(Math.Max(0,Array.IndexOf(keys,previous)));
            }
            string key=keys[type.Selected];changeModel.Text=L("Сменить: ","Switch: ")+SetName(_appearance.ForModel(key));
            long id=ids[Math.Max(0,who.Selected)];profile.Select(_appearance.ForActor(id));
            for(int i=0;i<ids.Length;i++)who.SetItemText(i,ids[i]==human?L("Ваш персонаж","Your character"):L("Участник #","Participant #")+ids[i]+" · "+WorldSkins.ActorName(ids[i],_language));
            buildingPreview.ShowModel(WorldSkins.Preview(key),capital:key=="capital");personPreview.ShowModel(WorldSkins.Person(id,id==human,L("Вы","You"),_language),true);
        }
        string Toggle(string set)=>set==AppearancePreferences.Cozy?AppearancePreferences.Classic:AppearancePreferences.Cozy;
        pack.ItemSelected+=index=>{
            _appearance=_appearance with { VisualPackId=index switch
            {
                2=>AppearancePreferences.Cartoon2,1=>AppearancePreferences.Refresh,_=>""
            }};
            SaveAppearance();
            Update();
        };
        worldSet.Pressed+=()=>{_appearance=_appearance with {WorldSet=Toggle(_appearance.WorldSet)};SaveAppearance();Update();};
        peopleSet.Pressed+=()=>{_appearance=_appearance with {PeopleSet=Toggle(_appearance.PeopleSet)};SaveAppearance();Update();};
        type.ItemSelected+=_=>Update();who.ItemSelected+=_=>Update();
        changeModel.Pressed+=()=>{string key=keys[type.Selected];_appearance=_appearance.WithModel(key,Toggle(_appearance.ForModel(key)));SaveAppearance();Update();};
        profile.ItemSelected+=index=>{_appearance=_appearance.WithActor(ids[who.Selected],(int)index);SaveAppearance();Update();};
        next.Pressed+=()=>{long id=ids[who.Selected];_appearance=_appearance.WithActor(id,(_appearance.ForActor(id)+1)%AppearanceCatalog.People.Length);SaveAppearance();Update();};
        void Close(){_appearanceDialog=null;dialog.QueueFree();}
        dialog.Confirmed+=Close;dialog.Canceled+=Close;AddChild(dialog);UiSafeArea.Popup(dialog,this,new(820,690));Update();
    }
    private string ModelTitle(string key)=>key switch
    {
        "shop"=>L("Торговая лавочка","Trading stall"),"capital"=>L("Ратуша","Town hall"),"terminal"=>L("Грузовой терминал","Freight terminal"),"dealership"=>L("Автосалон столицы","Capital dealership"),"truck"=>L("Грузовик","Delivery truck"),"equipment"=>L("Добывающая техника","Harvesting equipment"),
        _ when key.StartsWith("resource:",StringComparison.Ordinal)=>L("Ресурс: ","Resource: ")+PlayerText.Item(_language,key[9..]),
        _=>PlayerText.Building(_language,key)
    };
}

public partial class Playfield
{
    private AcceptDialog? _gameSettingsDialog;

    private void OpenGameSettings()
    {
        if(_gameSettingsDialog is not null)return;
        var dialog=new AcceptDialog
        {
            Name="GameSettingsDialog",Title=L("Настройки","Settings"),DialogText="",
            OkButtonText=L("Готово","Done"),Theme=TabletDesign.Theme
        };
        dialog.AddThemeStyleboxOverride("panel",TabletDesign.Card());
        dialog.AddThemeStyleboxOverride("embedded_border",TabletDesign.Box("f7f3e8",18,16));
        StyleGameWindow(dialog);
        _gameSettingsDialog=dialog;
        var scroll=new ScrollContainer{FollowFocus=true,HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};
        var body=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};
        body.AddThemeConstantOverride("separation",10);scroll.AddChild(body);dialog.AddChild(scroll);

        void Close()
        {
            _gameSettingsDialog=null;
            dialog.Hide();
            dialog.QueueFree();
        }

        body.AddChild(TabletDesign.Heading(L("Общие настройки игры","Game preferences"),21));
        var global=new HFlowContainer();body.AddChild(global);
        global.AddChild(GameUi.Button("DisplayMode",L("Полный экран / окно","Fullscreen / window"),ToggleFullscreen));
        global.AddChild(GameUi.Button("GameAudio",L("Звук и реплики","Audio and speech"),()=>{Close();OpenFeedbackSettings();}));
        global.AddChild(GameUi.Button("GameAppearance",L("Оформление и персонажи","Appearance and characters"),()=>{Close();OpenAppearanceSettings();}));
        if(_stage!=null)
        {
            global.AddChild(GameUi.Button("ResetCamera",L("Вернуть камеру","Reset camera"),ResetCamera));
            body.AddChild(new Label {AutowrapMode=TextServer.AutowrapMode.WordSmart,Text=L(
                "Камера · тяните правой кнопкой мыши или пальцем по миру. Масштаб — колесом или двумя пальцами. Home возвращает исходный вид.",
                "Drag with the right mouse button or one finger to orbit. Scroll or pinch to zoom. Home resets the view.")});
        }
        global.AddChild(GameUi.Button("GameLanguage",L("English","Русский"),()=>{
            Close();
            if(_surface!=Surface.Maps){ChangeLanguage();return;}
            string worldName=_mapSelection?.WorldName??"",seed=_mapSelection?.SeedText??"";
            _language=_language=="ru"?"en":"ru";
            Callable.From(()=>{ShowMaps();_mapSelection?.RestoreDraft(worldName,seed);}).CallDeferred();
        }));
        ResourceControls(body);
        var advanced=new CheckButton{Name="InterfaceAdvanced",Text=L("Расширенный интерфейс","Advanced interface"),ButtonPressed=!_friendly};
        advanced.Toggled+=on=>SetSimple(!on);body.AddChild(advanced);
        var guide=new CheckButton{Name="StarterGuide",Text=L("Подсказка текущей цели","Current-goal hint"),ButtonPressed=_guideVisible};
        guide.Toggled+=on=>{_guideVisible=on;SaveInterface();Refresh();};body.AddChild(guide);

        if(_surface==Surface.Menu)
        {
            body.AddChild(TabletDesign.Heading(L("Текущий мир","Current world"),19));
            var outlines=new CheckButton{Name="OwnershipOutlines",Text=L("Контуры участков на поле","Plot outlines in the world"),ButtonPressed=_showOwnership};
            outlines.Toggled+=on=>{_showOwnership=on;_hudPlots?.SetPressedNoSignal(on);_cityMapPanel?.SetWorldOwnership(on);SaveCityExperience();Refresh();};
            body.AddChild(outlines);
        }
        dialog.Confirmed+=Close;dialog.Canceled+=Close;AddChild(dialog);
        UiSafeArea.Popup(dialog,this,new(590,460));
    }
}
