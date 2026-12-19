using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace VpmLinux;

public partial class MainWindow
{
    record Picture(string Archive, string Name, string Kind, bool Texture);
    record Link(string Title, Package Target)
    {
        public override string ToString() => Title;
    }
    const int PerPage = 12;
    int page;
    readonly List<Bitmap> images = [];
    Picture[] pictures = [];
    CancellationTokenSource reading = new(), decoding = new();
    readonly DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(145) };
    void SetupPreview()
    {
        PreviewKind.SelectionChanged += (_, _) => { page = 0; DrawPage(); };
        Prev.Click += (_, _) => { page--; DrawPage(); };
        Next.Click += (_, _) => { page++; DrawPage(); };
        delay.Tick += async (_, _) => { delay.Stop(); await ReadSelection(); };
        foreach (var list in new[] { Forward, Reverse }) list.DoubleTapped += (_, _) =>
        {
            if (list.SelectedItem is Link { Target: Package target })
            {
                Clear();
                var row = Rows.ItemsSource.Cast<Row>().FirstOrDefault(r => r.P == target);
                if (row != null) { Rows.SelectedItem = row; Rows.ScrollIntoView(row); }
            }
        };
        Closed += (_, _) => { delay.Stop(); reading.Cancel(); FreeImages(); };
    }
    void FreeImages()
    {
        decoding.Cancel();
        Gallery.Children.Clear();
        foreach (var image in images) image.Dispose();
        images.Clear();
    }
    void ShowSelection()
    {
        delay.Stop();
        reading.Cancel();
        FreeImages();
        pictures = [];
        page = 0;
        Page.Text = PreviewHint.Text = Issues.Text = Info.Text = CurrentPath.Text = "";
        Files.Items.Clear();
        Forward.ItemsSource = Reverse.ItemsSource = null;
        ForwardTab.Header = "依赖";
        ReverseTab.Header = "被依赖";
        var selected = Selected;
        bool any = selected.Length > 0;
        WithDeps.IsEnabled = WithMenu.IsEnabled = MoveTo.IsEnabled = MoveMenu.IsEnabled = any;
        LoadOnly.IsEnabled = LoadMenu.IsEnabled = selected.Any(p => !p.Loaded);
        Unload.IsEnabled = UnloadMenu.IsEnabled = selected.Any(p => p.Loaded);
        Tabs.IsVisible = any;
        Overview.IsVisible = !any;
        if (!any)
        {
            CurrentName.Text = "资源包详情";
            CurrentPath.Text = "从左侧列表选择资源包，查看预览、依赖和包内文件。";
            DetailHint.Text = "绿色代表 AddonPackages，蓝色代表 AllPackages。";
            SelectionSummary.Text = "按住 Ctrl 或 Shift 多选";
            return;
        }
        var first = selected[0];
        SelectionSummary.Text = $"已选 {selected.Length:N0} 个   ·   {selected.Sum(p => p.Size) / 1048576d:N1} MiB";
        CurrentName.Text = selected.Length == 1 ? first.Name : $"已选 {selected.Length:N0} 个资源包";
        CurrentPath.Text = selected.Length == 1 ? first.FilePath : "合并显示预览和依赖。文件树与说明展示首个包。";
        Issues.Text = first.Error != "" ? first.Error : first.Duplicate ? "存在同名文件，请核对路径和大小。" :
            first.Missing.Count > 0 ? $"存在 {first.Missing.Count} 个缺失或无法读取的依赖。" : "";
        DetailHint.Text = "点击缩略图放大，双击依赖项定位到对应包。";
        Info.Text = $"{first.Name}\n{first.License}   ·   {first.SizeText}   ·   {first.Date:g}\n{first.FileCount} 个文件   ·   {first.Pictures} 张图片\n\n{first.Description}";
        Prev.IsEnabled = Next.IsEnabled = false;
        PreviewHint.Text = "正在读取包内目录…";
        delay.Start();
    }

    async Task ReadSelection()
    {
        var selected = Selected;
        if (selected.Length == 0 || lib == null) return;
        reading = new();
        var token = reading.Token;
        var root = lib.Root;
        try
        {
            static string Prefix(Package p) => p == null ? "[缺失]  " : p.Loaded ? "[加载]  " : "[仓库]  ";
            var links = selected.SelectMany(p => p.Needs).Distinct().Select(name =>
            {
                var p = lib.Resolve(name);
                return new Link(Prefix(p) + name + (p != null && p.Name != name ? "  →  " + p.Version : ""), p);
            }).OrderBy(x => x.Target != null).ThenBy(x => x.Title).ToArray();
            var back = selected.SelectMany(p => p.Reverse).Distinct().OrderBy(p => p.Name).Select(p => new Link(Prefix(p) + p.Name, p)).ToArray();
            Forward.ItemsSource = links;
            Reverse.ItemsSource = back;
            ForwardTab.Header = $"依赖 {links.Length}";
            ReverseTab.Header = $"被依赖 {back.Length}";
            var found = new List<Picture>();
            var files = new List<string>();
            int skipped = 0;
            await Task.Run(() =>
            {
                foreach (var p in selected)
                {
                    token.ThrowIfCancellationRequested();
                    if (p.FileCount == 0 || (p != selected[0] && p.Pictures == 0)) continue;
                    var path = Path.Combine(root, p.FilePath);
                    try
                    {
                        using var zip = ZipFile.OpenRead(path);
                        foreach (var entry in zip.Entries)
                        {
                            if (entry.Name.Length == 0) continue;
                            if (p == selected[0]) files.Add(entry.FullName.Replace('\\', '/'));
                            if (!VarReader.Picture(entry.Name)) continue;
                            var kind = VarReader.TypeOf(entry.FullName);
                            var texture = entry.FullName.Contains("/textures/", StringComparison.OrdinalIgnoreCase)
                                || entry.Length > 4 * 1024 * 1024;
                            found.Add(new Picture(path, entry.FullName, kind, texture));
                        }
                    }
                    catch (Exception) { skipped++; }
                }
            }, token);
            if (token.IsCancellationRequested) return;
            if (skipped > 0) Issues.Text += $"  {skipped} 个包无法读取。";
            if (files.Count > 0) AddFiles(Files, files, "");
            pictures = found.OrderBy(x => x.Texture ? 2 : x.Kind == "场景" ? 0 : 1).ToArray();
            DrawPage();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { if (!token.IsCancellationRequested) PreviewHint.Text = e.Message; }
    }

    static void AddFiles(ItemsControl parent, List<string> paths, string prefix)
    {
        var groups = paths.GroupBy(x => x[prefix.Length..].Split('/', 2)[0]).OrderBy(x => x.Key);
        foreach (var g in groups)
        {
            var path = prefix + g.Key;
            var children = g.Where(x => x.Length > path.Length).ToList();
            var node = new TreeViewItem { Header = children.Count == 0 ? g.Key : $"{g.Key}  ({children.Count})" };
            if (children.Count > 0)
            {
                node.Items.Add("…");
                node.Expanded += (_, e) =>
                {
                    if (e.Source != node || node.Items.Count == 0 || node.Items[0] is not string) return;
                    node.Items.Clear();
                    AddFiles(node, children, path + "/");
                };
            }
            parent.Items.Add(node);
        }
    }

    static Bitmap Decode(ZipArchive zip, Picture picture, int width)
    {
        using var data = VarReader.ReadLimited(zip.GetEntry(picture.Name) ?? throw new IOException("找不到图片"));
        using var codec = SkiaSharp.SKCodec.Create(data);
        if (codec == null || codec.Info.Width < 1 || codec.Info.Height < 1 || (long)codec.Info.Width * codec.Info.Height > 70000000)
            throw new InvalidDataException("无法解码或图片过大");
        var w = Math.Clamp((int)Math.Min(width, width * (double)codec.Info.Width / codec.Info.Height), 1, codec.Info.Width);
        data.Position = 0;
        return Bitmap.DecodeToWidth(data, w);
    }

    async void DrawPage()
    {
        FreeImages();
        decoding = new();
        var token = decoding.Token;
        var all = PreviewKind.SelectedIndex == PreviewKind.ItemCount - 1;
        var choices = pictures.Where(x => all || (!x.Texture && (PreviewKind.SelectedIndex == 0 || x.Kind == (string)PreviewKind.SelectedItem))).ToArray();
        var pages = (choices.Length + PerPage - 1) / PerPage;
        page = Math.Clamp(page, 0, Math.Max(0, pages - 1));
        Prev.IsEnabled = page > 0;
        Next.IsEnabled = page + 1 < pages;
        Page.Text = pages == 0 ? "" : $"{page + 1} / {pages}  ·  {choices.Length} 张";
        PreviewHint.Text = pages == 0 ? (pictures.Length > 0 ? "该分类无预览，试试“所有图片（含贴图）”。" : "包内没有可预览的图片。") : "";
        int failed = 0;
        foreach (var pic in choices.Skip(page * PerPage).Take(PerPage))
        {
            if (token.IsCancellationRequested) return;
            try
            {
                var thumb = await Task.Run(() => { using var zip = ZipFile.OpenRead(pic.Archive); return Decode(zip, pic, 300); });
                if (token.IsCancellationRequested) { thumb.Dispose(); return; }
                images.Add(thumb);
                var tile = new Button
                {
                    Padding = new Thickness(3),
                    Margin = new Thickness(3),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new StackPanel
                    {
                        Spacing = 4,
                        Children ={
                        new Image{Source=thumb,Height=114,Stretch=Stretch.Uniform},
                        new TextBlock{Text=Path.GetFileNameWithoutExtension(pic.Name),TextTrimming=TextTrimming.CharacterEllipsis,
                            FontSize=12,HorizontalAlignment=HorizontalAlignment.Center}}
                    }
                };
                ToolTip.SetTip(tile, Path.GetFileName(pic.Archive) + "\n" + pic.Name);
                tile.Click += async (_, _) =>
                {
                    try
                    {
                        using var zip = ZipFile.OpenRead(pic.Archive);
                        using var full = Decode(zip, pic, 1600);
                        await new Window
                        {
                            Title = pic.Name,
                            Width = 880,
                            Height = 740,
                            WindowStartupLocation = WindowStartupLocation.CenterOwner,
                            Content = new Image { Source = full, Stretch = Stretch.Uniform }
                        }.ShowDialog(this);
                    }
                    catch (Exception e) { await Message(e.Message); }
                };
                Gallery.Children.Add(tile);
            }
            catch (Exception) { failed++; }
        }
        if (failed > 0 && !token.IsCancellationRequested) PreviewHint.Text = $"本页有 {failed} 张图片过大或无法解码。";
    }
}
