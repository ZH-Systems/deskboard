using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace ZatchBridge;

internal sealed class DockerChoice(string name,bool available,bool selected) : INotifyPropertyChanged
{
    public string Name {get;}=name;
    public string Label=>available?Name:Name+" (not currently present)";
    public bool Available {get;}=available;
    private bool isSelected=selected;
    public bool Selected
    {
        get=>isSelected;
        set{if(isSelected!=value){isSelected=value;PropertyChanged?.Invoke(this,new(nameof(Selected)));}}
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public partial class DockerWindow : Window
{
    private readonly Func<Bridge?> getBridge;
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    private List<DockerChoice> choices=[];
    private ICollectionView? view;
    private DockerCatalog? loaded;
    private bool busy,initializing=true,edited;

    public DockerWindow(Func<Bridge?> bridge)
    {
        getBridge=bridge;
        InitializeComponent();
        initializing=false;
        Loaded+=(_,_)=>{RefreshInventory();timer.Start();};
        timer.Tick+=(_,_)=>{if(loaded==null&&!busy)RefreshInventory();else UpdateControls();};
        Closed+=(_,_)=>timer.Stop();
    }

    private void RefreshInventory()
    {
        var catalog=getBridge()?.CurrentDockerCatalog;
        if(catalog?.Monitoring!="enabled")
        {
            UpdateControls();
            return;
        }
        initializing=true;
        try
        {
            loaded=catalog;
            var present=catalog.Containers.ToHashSet(StringComparer.Ordinal);
            var selected=(catalog.Mode=="all"?catalog.Containers.Take(catalog.Limit):catalog.Selected).ToHashSet(StringComparer.Ordinal);
            choices=catalog.Containers.Concat(catalog.Selected).Distinct(StringComparer.Ordinal)
                .OrderBy(n=>n,StringComparer.OrdinalIgnoreCase).ThenBy(n=>n,StringComparer.Ordinal)
                .Select(n=>new DockerChoice(n,present.Contains(n),selected.Contains(n))).ToList();
            foreach(var choice in choices)choice.PropertyChanged+=(_,_)=>{if(!initializing){edited=true;UpdateControls();}};
            view=CollectionViewSource.GetDefaultView(choices);
            view.Filter=o=>o is DockerChoice choice&&choice.Name.Contains(SearchBox.Text.Trim(),StringComparison.OrdinalIgnoreCase);
            ContainerList.ItemsSource=view;
            AllRadio.IsChecked=catalog.Mode=="all";
            SelectedRadio.IsChecked=catalog.Mode=="selected";
            edited=false;
        }
        finally{initializing=false;}
        UpdateControls();
    }

    private void UpdateControls()
    {
        if(initializing)return;
        var current=getBridge()?.CurrentDockerCatalog;
        bool live=current?.Monitoring=="enabled";
        int limit=current?.Limit??loaded?.Limit??0;
        int checkedCount=choices.Count(c=>c.Selected);
        bool all=AllRadio.IsChecked==true;
        if(!live)
            InventoryStatus.Text=current?.Monitoring switch{
                "disabled"=>"Docker monitoring is disabled on the Linux server.",
                "unavailable"=>"Docker inventory is unavailable. Check the Linux collector.",
                _=>"Waiting for fresh inventory. Check the Linux agent and new broker ACL."
            };
        else
        {
            bool changed=loaded!=null&&!current!.Containers.SequenceEqual(loaded.Containers,StringComparer.Ordinal);
            InventoryStatus.Text=$"{current!.Containers.Length} containers found | {current.Visible} currently displayed"+
                (current.InventoryCapped?" | Inventory limited to 128":"")+
                (changed?" | Inventory changed, refresh list":"");
        }
        SelectionCount.Text=loaded==null?"Waiting for initial inventory":
            all?$"Automatic mode displays up to {limit} containers.":
            $"{checkedCount} selected of {limit} allowed"+(checkedCount>limit?" (deselect some before applying)":"")+
            (choices.Any(c=>c.Selected&&!c.Available)?" | Missing containers remain selected.":"");
        AllRadio.IsEnabled=SelectedRadio.IsEnabled=live&&!busy&&loaded!=null;
        ContainerList.IsEnabled=SelectButton.IsEnabled=ClearButton.IsEnabled=live&&!busy&&loaded!=null&&!all;
        SearchBox.IsEnabled=!busy&&loaded!=null;
        RefreshButton.IsEnabled=!busy;
        ApplyButton.IsEnabled=live&&!busy&&loaded!=null&&(all||checkedCount<=limit);
    }

    private void Mode_Changed(object sender,RoutedEventArgs e)
    {
        if(initializing)return;
        edited=true;UpdateControls();
    }
    private void Search_Changed(object sender,TextChangedEventArgs e)=>view?.Refresh();
    private void Refresh_Click(object sender,RoutedEventArgs e)
    {
        if(edited&&MessageBox.Show(this,"Discard unsaved changes and reload the saved selection?","Refresh inventory",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        RefreshInventory();
    }
    private void Select_Click(object sender,RoutedEventArgs e)
    {
        if(view==null)return;
        int remaining=(getBridge()?.CurrentDockerCatalog?.Limit??loaded?.Limit??0)-choices.Count(c=>c.Selected);
        foreach(var choice in view.Cast<DockerChoice>().Where(c=>!c.Selected).Take(Math.Max(0,remaining)).ToArray())
            choice.Selected=true;
    }
    private void Clear_Click(object sender,RoutedEventArgs e)
    {
        foreach(var choice in choices)choice.Selected=false;
    }
    private async void Apply_Click(object sender,RoutedEventArgs e)
    {
        var bridge=getBridge();
        if(bridge==null||busy)return;
        var selection=AllRadio.IsChecked==true?new DockerSelection("all",[]):
            new DockerSelection("selected",choices.Where(c=>c.Selected).Select(c=>c.Name).ToArray());
        busy=true;UpdateControls();SaveStatus.Text="Saving visibility on Linux...";
        try{
            await bridge.SaveDockerSelectionAsync(selection);
            edited=false;
            SaveStatus.Text="Saved. The Services tab will refresh automatically.";
        }
        catch(Exception ex){SaveStatus.Text=ex.Message;}
        finally{busy=false;UpdateControls();}
    }
    private void Close_Click(object sender,RoutedEventArgs e)=>Close();
    protected override void OnClosing(CancelEventArgs e)
    {
        if(busy){e.Cancel=true;return;}
        base.OnClosing(e);
    }
}
