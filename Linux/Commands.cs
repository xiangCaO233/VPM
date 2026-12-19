using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace VpmLinux;

public partial class MainWindow
{
    static SelectableTextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    Task Message(string message) => Dialog("VPM Linux", Note(message), "知道了", false);
    async Task<bool> Dialog(string title, Control content, string action, bool cancel = true)
    {
        var w = new Window
        {
            Title = title,
            Width = 530,
            SizeToContent = SizeToContent.Height,
            MaxHeight = Math.Min(700, Bounds.Height - 10),
            Background = Background,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var ok = new Button { Content = action };
        var no = new Button { Content = "取消", IsCancel = true, IsVisible = cancel };
        ok.Click += (_, _) => w.Close(true);
        no.Click += (_, _) => w.Close(false);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 12,
            Margin = new Thickness(0, 18, 0, 0),
            Children = { no, ok }
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        w.Content = new DockPanel { Margin = new Thickness(20), Children = { buttons, new ScrollViewer { Content = content } } };
        return await w.ShowDialog<bool>(this);
    }
    async Task Transfer(string mode)
    {
        if (busy || lib == null) return;
        var manager = new Moves(lib);
        var selected = Selected;
        var details = new List<string>();
        List<Move> plan;
        try
        {
            if (mode == "undo") plan = manager.Undo();
            else
            {
                var items = mode == "deps" ? Library.Closure(selected) : selected.ToHashSet();
                var dest = mode == "off" ? Library.Store : Library.Active;
                if (mode == "move")
                {
                    dest = await Pick("选择同一文件系统中的目标目录", settings.Destination == "" ? lib.Root : settings.Destination);
                    if (dest == null) return;
                    if (dest == lib.Root) throw new IOException("请选择子目录，避免将资源散放在游戏根目录。");
                    settings.Destination = dest;
                    settings.Save();
                    if (!new[] { Library.Store, Library.Active }.Any(d => (dest + "/").StartsWith(Path.Combine(lib.Root, d) + "/")))
                        details.Add("目标在两个扫描目录之外，移动后将从列表移除。");
                }
                plan = manager.Plan(items, dest);
                if (mode == "off" || mode == "move")
                {
                    var impacted = items.Where(p => p.Loaded).SelectMany(p => p.Reverse).Where(p => p.Loaded && !items.Contains(p)).Distinct().ToList();
                    if (impacted.Count > 0) details.Add($"可能影响 {impacted.Count} 个已加载的包，包括 " + string.Join("、", impacted.Take(5).Select(p => p.Name)));
                    details.Add("存档、预设或脚本可能另有引用。");
                }
                else
                {
                    var missing = items.SelectMany(p => p.Missing).Distinct().ToList();
                    if (missing.Count > 0) details.Add($"仍缺 {missing.Count} 个依赖，包括 " + string.Join("、", missing.Take(6)));
                }
            }
            if (plan.Count == 0) { await Message("没有需要移动的包。" + string.Join("\n", details)); return; }
            details.Add($"将移动 {plan.Count} 个文件（共 {plan.Sum(m => m.Size) / 1048576d:N1} MiB），保留子目录。仅能撤销最近一批。");
            details.AddRange(plan.Take(40).Select(m => m.Source + "\n→ " + m.Target));
            if (plan.Count > 40) details.Add($"另有 {plan.Count - 40} 项");
            if (!await Dialog("核对文件移动", Note(string.Join("\n\n", details)), "确认移动")) return;
            busy = moving = true;
            Enable(false);
            Status.Text = "正在移动，请稍候…";
            await Task.Run(() => manager.Run(plan));
            await Scan();
            Status.Text = $"已移动 {plan.Count} 个文件，可撤销本次操作。";
        }
        catch (Exception ex) { await Message(ex.Message); if (moving) await Scan(); }
        finally { busy = moving = false; Enable(lib != null); }
    }
    async Task Export()
    {
        try
        {
            var result = await StorageProvider.SaveFilePickerAsync(new() { Title = "导出资源包异常清单", SuggestedFileName = "VPM-issues.tsv", DefaultExtension = "tsv" });
            if (result == null) return;
            await using var output = await result.OpenWriteAsync();
            output.SetLength(0);
            await WriteReport(lib, output);
            Status.Text = "已导出 " + result.Name;
        }
        catch (Exception ex) { await Message(ex.Message); }
    }

    public static async Task WriteReport(Library lib, Stream output)
    {
        await using var writer = new StreamWriter(output, new System.Text.UTF8Encoding(true));
        await writer.WriteLineAsync("相对路径\t字节\t异常\t重复\t缺失或不可读的依赖");
        static string Field(string value)
        {
            value = value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
            return value.Length > 0 && "=+-@".Contains(value[0]) ? "'" + value : value;
        }
        foreach (var p in lib.Packages.Where(p => p.Error != "" || p.Duplicate || p.Missing.Count > 0))
            await writer.WriteLineAsync(string.Join("\t", Field(p.FilePath), p.Size, Field(p.Error), p.Duplicate ? "是" : "", Field(string.Join(", ", p.Missing))));
    }
}
