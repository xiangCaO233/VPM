using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace VpmLinux;

public record Row(Package P)
{
    public string Tags => string.Join("   ", P.Types) + "     ·     " + P.Date.ToString("yyyy-MM-dd");
    public IBrush Stripe => P.Error != "" || P.Duplicate ? Brushes.SandyBrown : P.Loaded ? Brushes.MediumAquamarine : Brushes.CornflowerBlue;
}
public record Facet(string Label, int Count, Func<Package, bool> Match);

public partial class MainWindow : Window
{
    readonly Settings settings;
    Library lib;
    bool updating, busy, descending, moving;
    string appliedSearch = "";
    readonly HashSet<string> excluded = [];
    readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(180) };
    Package[] Selected => Rows.SelectedItems.Cast<Row>().Select(x => x.P).ToArray();
    ComboBox[] Filters => [Kinds, Folders, Authors, Licenses, Dates, Sizes];

    public MainWindow() : this(new Settings()) { }
    public MainWindow(Settings config)
    {
        InitializeComponent();
        settings = config;
        if (Screens.Primary is { } screen)
        {
            Width = Math.Min(Width, screen.WorkingArea.Width / screen.Scaling - 32);
            Height = Math.Min(Height, screen.WorkingArea.Height / screen.Scaling - 64);
        }
        updating = true;
        Init(Kinds, "全部类型", VarReader.Categories);
        Init(PreviewKind, "全部预览", [.. VarReader.Categories, "所有图片（含贴图）"]);
        Init(Dates, "全部日期", ["今天", "过去 7 天", "过去 30 天", "过去一年"]);
        Init(Sizes, "全部大小", ["小于 1 MiB", "1 至 10 MiB", "10 至 100 MiB", "100 MiB 以上"]);
        Init(OrderBy, "按名称", ["按日期", "按大小", "按依赖数", "按被依赖数", "按缺失数"]);
        foreach (var control in Filters) control.SelectionChanged += (_, _) => Filter();
        Statuses.SelectionChanged += (_, _) => Filter();
        OrderBy.SelectionChanged += (_, _) => { descending = OrderBy.SelectedIndex != 0; Filter(); };
        Direction.Click += (_, _) => { descending = !descending; Filter(); };
        debounce.Tick += (_, _) => { debounce.Stop(); Filter(); };
        Search.TextChanged += (_, _) => { if (!updating) { debounce.Stop(); if ((Search.Text ?? "") != appliedSearch) debounce.Start(); } };
        Rows.SelectionChanged += (_, _) => { if (!updating) ShowSelection(); };
        Reset.Click += (_, _) => Clear();
        Exclude.Click += async (_, _) => await Exclusions();
        Refresh.Click += async (_, _) => await Scan(true);
        Choose.Click += async (_, _) => await PickRoot();
        Play.Click += async (_, _) =>
        {
            try { Start("lutris", $"lutris:rungameid/{settings.LutrisId}"); }
            catch (Exception e) { await Message(e.Message); }
        };
        WithDeps.Click += async (_, _) => await Transfer("deps");
        WithMenu.Click += async (_, _) => await Transfer("deps");
        LoadOnly.Click += async (_, _) => await Transfer("load");
        LoadMenu.Click += async (_, _) => await Transfer("load");
        UnloadAll.Click += async (_, _) => await Transfer("offAll");
        Unload.Click += async (_, _) => await Transfer("off");
        UnloadMenu.Click += async (_, _) => await Transfer("off");
        MoveTo.Click += async (_, _) => await Transfer("move");
        MoveMenu.Click += async (_, _) => await Transfer("move");
        Undo.Click += async (_, _) => await Transfer("undo");
        CopyMenu.Click += async (_, _) => { if (Clipboard != null) await Clipboard.SetTextAsync(string.Join("\n", Selected.Select(p => p.Name))); };
        OpenMenu.Click += async (_, _) =>
        {
            try { if (Selected.FirstOrDefault() is Package p) Start("xdg-open", Path.Combine(lib.Root, p.Folder)); }
            catch (Exception e) { await Message(e.Message); }
        };
        Report.Click += async (_, _) => await Export();
        SetupPreview();
        updating = false;
        Closing += (_, e) => { if (moving) e.Cancel = true; };
        Opened += async (_, _) =>
        {
            if (string.IsNullOrEmpty(settings.Root)) { Enable(false); await PickRoot(); }
            else await Scan();
        };
    }
    static void Start(string command, string argument) => Process.Start(new ProcessStartInfo(command) { ArgumentList = { argument }, UseShellExecute = false });
    static void Init(ComboBox box, string first, IEnumerable<string> items)
    {
        var previous = box.SelectedItem as string;
        string[] choices = [first, .. items];
        box.ItemsSource = choices;
        box.SelectedIndex = Math.Max(0, Array.IndexOf(choices, previous));
    }
    void Enable(bool value)
    {
        Workspace.IsEnabled = Report.IsEnabled = value;
        Choose.IsEnabled = !busy;
        Refresh.IsEnabled = !busy && !string.IsNullOrEmpty(settings.Root);
        Play.IsVisible = settings.LutrisId > 0;
        Play.IsEnabled = value;
        UnloadAll.IsEnabled = value && lib.Packages.Any(p => p.Loaded);
        Undo.IsEnabled = value && File.Exists(Path.Combine(Local.State, Local.Id(lib.Root) + "-moves.json"));
    }
    async Task PickRoot()
    {
        var dir = await Pick("选择 VaM 根目录", settings.Root);
        if (dir == null) return;
        if (!Directory.Exists(Path.Combine(dir, Library.Active))) { await Message("找不到 AddonPackages，请选择 VaM 根目录。"); return; }
        if (Path.TrimEndingDirectorySeparator(settings.Root) != Path.TrimEndingDirectorySeparator(dir))
        {
            settings.Root = dir;
            settings.LutrisId = 0;
            settings.Destination = "";
            Clear();
        }
        settings.Save();
        await Scan();
    }
    async Task<string> Pick(string title, string start)
    {
        var result = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = Directory.Exists(start) ? await StorageProvider.TryGetFolderFromPathAsync(start) : null
        });
        return result.FirstOrDefault()?.TryGetLocalPath();
    }
    async Task Scan(bool refresh = false)
    {
        busy = true;
        Enable(false);
        RootPath.Text = settings.Root;
        Status.Text = "正在建立资源包索引…";
        var timer = Stopwatch.StartNew();
        try
        {
            var current = new Library(settings.Root);
            await Task.Run(() => current.Scan((done, total) => Dispatcher.UIThread.Post(() =>
            {
                if (busy) Status.Text = $"正在扫描  {done:N0} / {total:N0}";
            }), refresh));
            lib = current;
            var all = lib.Packages;
            var elapsed = timer.Elapsed.TotalSeconds;
            updating = true;
            Init(Authors, "全部作者", all.Select(x => x.Author).Distinct().Order());
            Init(Folders, "全部子目录", all.Select(x => x.Folder).Distinct().Order());
            Init(Licenses, "全部许可", all.Select(x => x.License).Distinct().Order());
            var n = Statuses.SelectedIndex;
            Facet Item(string title, Func<Package, bool> match) => new(title, all.Count(match), match);
            bool Good(Package p) => p.Error == "" && !p.Duplicate;
            Statuses.ItemsSource = new Facet[]{
                Item("全部资源包",p=>true),Item("已加载",p=>p.Loaded),Item("仓库",p=>!p.Loaded),
                Item("无依赖",p=>Good(p)&&p.Needs.Length==0),
                Item("无被依赖",p=>Good(p)&&p.Reverse.Count==0),
                Item("缺少依赖",p=>p.Missing.Count>0),
                Item("旧版本",p=>p.Old),Item("同名重复",p=>p.Duplicate),Item("读取异常",p=>p.Error!="")};
            Statuses.SelectedIndex = Math.Max(0, n);
            TypeCounts.Children.Clear();
            foreach (var kind in VarReader.Categories)
            {
                var button = new Button
                {
                    Content = $"{kind}    {all.Count(p => p.Types.Contains(kind)):N0}",
                    Margin = new Thickness(3),
                    HorizontalAlignment = HorizontalAlignment.Stretch
                };
                button.Click += (_, _) => { Clear(); Kinds.SelectedItem = kind; };
                TypeCounts.Children.Add(button);
            }
            Stats.Text = $"{all.Length:N0} 个资源包    ·    {all.Sum(x => x.Size) / 1073741824d:N1} GiB    ·    {all.Count(p => p.Loaded):N0} 已加载";
            Status.Text = $"扫描 {elapsed:0.00} 秒   ·   缓存命中 {lib.Hits:N0}   ·   绿色已加载，蓝色在仓库，橙色待核查";
            updating = false;
            Filter();
        }
        catch (Exception e) { lib = null; Status.Text = "扫描失败"; await Message(e.GetBaseException().Message); }
        finally { busy = updating = false; Enable(lib != null); }
    }

    void Clear()
    {
        updating = true;
        debounce.Stop();
        excluded.Clear();
        Search.Text = "";
        foreach (var box in Filters) if (box.ItemCount > 0) box.SelectedIndex = 0;
        if (Statuses.ItemCount > 0) Statuses.SelectedIndex = 0;
        updating = false;
        Filter();
    }
    void Filter()
    {
        if (updating || lib == null || Statuses.SelectedItem is not Facet facet) return;
        if (Status.Text?.StartsWith("无被依赖") == true) Status.Text = "绿色已加载，蓝色在仓库，橙色待核查";
        Direction.Content = descending ? "↓" : "↑";
        Excluded.Text = "排除  " + string.Join("、", excluded);
        Excluded.IsVisible = excluded.Count != 0;
        var query = lib.Packages.Where(facet.Match);
        appliedSearch = Search.Text ?? "";
        var terms = appliedSearch.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length > 0) query = query.Where(p => terms.All(term => p.FilePath.Contains(term, StringComparison.OrdinalIgnoreCase)
            || p.Needs.Any(d => d.Contains(term, StringComparison.OrdinalIgnoreCase))));
        if (Kinds.SelectedIndex > 0) query = query.Where(p => p.Types.Contains((string)Kinds.SelectedItem));
        if (excluded.Count > 0) query = query.Where(p => !p.Types.Any(excluded.Contains));
        if (Authors.SelectedIndex > 0) query = query.Where(p => p.Author == (string)Authors.SelectedItem);
        if (Folders.SelectedIndex > 0) query = query.Where(p => p.Folder == (string)Folders.SelectedItem);
        if (Licenses.SelectedIndex > 0) query = query.Where(p => p.License == (string)Licenses.SelectedItem);
        if (Dates.SelectedIndex > 0)
        {
            var since = Dates.SelectedIndex switch { 1 => DateTime.Today, 2 => DateTime.Now.AddDays(-7), 3 => DateTime.Now.AddDays(-30), _ => DateTime.Now.AddYears(-1) };
            query = query.Where(p => p.Date >= since);
        }
        if (Sizes.SelectedIndex > 0) query = query.Where(p => (p.Size switch { < 1048576 => 1, < 10485760 => 2, < 104857600 => 3, _ => 4 }) == Sizes.SelectedIndex);
        Func<Package, long> key = OrderBy.SelectedIndex switch
        {
            1 => p => p.Stamp,
            2 => p => p.Size,
            3 => p => p.Needs.Length,
            4 => p => p.Reverse.Count,
            5 => p => p.Missing.Count,
            _ => null
        };
        if (key != null) query = descending ? query.OrderByDescending(key) : query.OrderBy(key);
        else if (descending) query = query.Reverse();
        var rows = query.Select(p => new Row(p)).ToArray();
        updating = true;
        Rows.ItemsSource = rows;
        Rows.SelectedIndex = -1;
        if (rows.Length > 0) Rows.ScrollIntoView(0);
        updating = false;
        ResultCount.Text = $"{rows.Length:N0} 个包";
        ShowSelection();
        if (Statuses.SelectedIndex == 4) Status.Text = "无被依赖仅指包元数据，存档和脚本仍可能引用这些包。";
    }
    async Task Exclusions()
    {
        var panel = new StackPanel { Spacing = 4 };
        var list = VarReader.Categories.Select(x => new CheckBox { Content = x, IsChecked = excluded.Contains(x) }).ToList();
        var other = new Button { Content = "排除当前类型以外的所有类型", IsEnabled = Kinds.SelectedIndex > 0 };
        other.Click += (_, _) => { foreach (var item in list) item.IsChecked = !Equals(item.Content, Kinds.SelectedItem); };
        panel.Children.Add(other);
        foreach (var box in list) panel.Children.Add(box);
        if (await Dialog("排除含以下内容的资源包", panel, "应用筛选"))
        {
            excluded.Clear();
            foreach (var box in list.Where(b => b.IsChecked == true)) excluded.Add((string)box.Content);
            Filter();
        }
    }
}
