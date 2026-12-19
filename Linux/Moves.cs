using System.ComponentModel;
using System.Runtime.InteropServices;

namespace VpmLinux;

public record Move(string Source, string Target, long Size, long Stamp)
{
    public Move Back() => new(Target, Source, Size, Stamp);
    public void Check()
    {
        var file = new FileInfo(Source);
        if (!file.Exists || file.LinkTarget != null || file.Length != Size || file.LastWriteTimeUtc.Ticks != Stamp)
            throw new IOException("源文件有变化，请刷新后重试\n" + Source);
        if (Path.Exists(Target)) throw new IOException("目标已存在，操作已中止\n" + Target);
        if (!Source.EndsWith(".var", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(Source) != Path.GetFileName(Target))
            throw new IOException("无效的资源包路径");
        foreach (var path in new[] { Source, Target })
            for (var dir = Directory.GetParent(path); dir != null; dir = dir.Parent)
                if (dir.LinkTarget != null) throw new IOException("目录包含符号链接，无法移动\n" + dir.FullName);
    }

    // Same-volume atomic rename. Never copy then delete or overwrite on exFAT.
    [DllImport("libc", SetLastError = true, EntryPoint = "renameat2")]
    static extern int Rename(int fromDir, string from, int toDir, string to, uint flags);
    public void Apply()
    {
        Check();
        Directory.CreateDirectory(Path.GetDirectoryName(Target));
        if (Rename(-100, Source, -100, Target, 1) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            throw new IOException((error == 18 ? "不支持跨文件系统移动" : new Win32Exception(error).Message) + "\n" + Target);
        }
    }
}

public class Moves(Library lib)
{
    string Journal => Path.Combine(Local.State, Local.Id(lib.Root) + "-moves.json");
    public List<Move> Undo() => Local.Read<List<Move>>(Journal).AsEnumerable().Reverse()
        .Where(m => !Path.Exists(m.Source) && Path.Exists(m.Target)).Select(m => m.Back()).ToList();

    public List<Move> Plan(IEnumerable<Package> selected, string destination)
    {
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination, lib.Root));
        var toStore = target == Path.Combine(lib.Root, Library.Store);
        var result = new List<Move>();
        foreach (var p in selected)
        {
            var source = Path.Combine(lib.Root, p.FilePath);
            var dest = Path.Combine(target, p.Relative);
            if (dest == source) continue;
            // Unloading archives the original file by relative path, even if its
            // metadata cannot be parsed. Run still checks every target for conflicts.
            if (!(toStore && p.Loaded) && (p.Duplicate || p.Error != ""))
                throw new IOException("请先核查重复或异常包，或用「卸载」移入仓库。\n" + p.Name);
            result.Add(new Move(source, dest, p.Size, p.Stamp));
        }
        return result;
    }

    public static bool GameRunning()
    {
        foreach (var proc in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(proc), out _)) continue;
            try
            {
                if (File.ReadAllText(Path.Combine(proc, "comm")).Trim().Equals("VaM.exe", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return false;
    }

    public void Run(List<Move> moves, IProgress<int> progress = null)
    {
        if (moves.Count == 0) return;
        using var exclusive = File.Open(Journal + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (GameRunning()) throw new IOException("请先退出 VaM 再移动资源包");
        if (moves.Select(m => m.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count() != moves.Count)
            throw new IOException("批次中存在同名目标");
        foreach (var m in moves) m.Check();
        var old = Local.Read<List<Move>>(Journal);
        Local.Save(Journal, moves);
        var committed = new Stack<Move>();
        try
        {
            foreach (var move in moves)
            {
                move.Apply();
                committed.Push(move);
                if (committed.Count % 100 == 0 || committed.Count == moves.Count) progress?.Report(committed.Count);
            }
        }
        catch (Exception ex)
        {
            var errors = new List<string>();
            foreach (var m in committed)
                try { m.Back().Apply(); } catch (Exception err) { errors.Add(err.Message); }
            if (errors.Count == 0) Local.Save(Journal, old);
            else throw new IOException($"回退未完成，请核对 {Journal}\n" + string.Join("\n", errors.Take(5)), ex);
            throw;
        }
    }
}
