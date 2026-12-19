using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using VPM.Models;
using VPM.Services;
[assembly: System.Runtime.Versioning.SupportedOSPlatform("linux")]

namespace VpmLinux;

public static class Local
{
    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string DirectoryFor(string variable, string fallback)
    {
        var folder = Path.Combine(Environment.GetEnvironmentVariable(variable) ?? Path.Combine(Home, fallback), "vpm-linux");
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return folder;
    }
    public static string State => DirectoryFor("XDG_STATE_HOME", ".local/state");
    public static string Cache => DirectoryFor("XDG_CACHE_HOME", ".cache");
    public static string Id(string path) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path)))[..20];
    public static void Save<T>(string file, T data)
    {
        var tmp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = File.Create(tmp))
            {
                JsonSerializer.Serialize(stream, data);
                stream.Flush(true);
            }
            File.Move(tmp, file, true);
        }
        finally { File.Delete(tmp); }
    }
    public static T Read<T>(string file) where T : new()
    {
        if (!File.Exists(file)) return new();
        using var stream = File.OpenRead(file);
        return JsonSerializer.Deserialize<T>(stream) ?? new();
    }
}

public sealed class Package
{
    public string FilePath { get; set; }
    public long Size { get; set; }
    public long Stamp { get; set; }
    public string License { get; set; } = "未标明";
    public string Description { get; set; } = "";
    public string[] Types { get; set; } = [];
    public string[] Needs { get; set; } = [];
    public string Error { get; set; } = "";
    public int FileCount { get; set; }
    public int Pictures { get; set; }

    [JsonIgnore] public string Name => Path.GetFileNameWithoutExtension(FilePath);
    [JsonIgnore] public string Author => Name.Split('.', 2)[0];
    [JsonIgnore] public string Location => FilePath.Split('/', 2)[0];
    [JsonIgnore] public string Relative => FilePath[(FilePath.IndexOf('/') + 1)..];
    [JsonIgnore] public string Folder => Path.GetDirectoryName(FilePath);
    [JsonIgnore] public bool Loaded => Location == Library.Active;
    [JsonIgnore] public DateTime Date => new DateTime(Stamp, DateTimeKind.Utc).ToLocalTime();
    [JsonIgnore] public string Base => Name[..Math.Max(0, Name.LastIndexOf('.'))];
    [JsonIgnore] public int Version => int.TryParse(Name[(Name.LastIndexOf('.') + 1)..], out var v) ? v : -1;
    [JsonIgnore] public bool Duplicate { get; set; }
    [JsonIgnore] public bool Old { get; set; }
    [JsonIgnore] public List<string> Missing { get; } = [];
    [JsonIgnore] public List<Package> Dependencies { get; } = [];
    [JsonIgnore] public List<Package> Reverse { get; } = [];
    [JsonIgnore]
    public string SizeText => Size switch
    {
        >= 1073741824 => $"{Size / 1073741824d:0.00} GiB",
        >= 1048576 => $"{Size / 1048576d:0.0} MiB",
        _ => $"{Size / 1024d:0.#} KiB"
    };
    [JsonIgnore]
    public string Summary => $"{(Loaded ? "已加载" : "仓库")}  ·  {SizeText}  ·  依赖 {Needs.Length}  /  被依赖 {Reverse.Count}"
        + (Missing.Count > 0 ? $"  ·  缺 {Missing.Count}" : "") + (Duplicate ? "  ·  重复" : "") + (Error != "" ? "  ·  异常" : "");
}

public static class VarReader
{
    public static readonly string[] Categories = ["场景", "服装", "发型", "外观", "姿势", "变形", "资产", "脚本", "皮肤", "子场景", "预设", "其他"];
    public static string TypeOf(string path)
    {
        var p = "/" + path.Replace('\\', '/').ToLowerInvariant();
        if (p.Contains("/saves/scene/")) return "场景";
        if (p.Contains("/clothing/")) return "服装";
        if (p.Contains("/hair/")) return "发型";
        if (p.Contains("/appearance/") || p.Contains("/saves/person/")) return "外观";
        if (p.Contains("/pose/") || p.Contains("/poses/")) return "姿势";
        if (p.Contains("/morphs/") || p.EndsWith(".vmi") || p.EndsWith(".vmb")) return "变形";
        if (p.Contains("/assets/") || p.EndsWith(".assetbundle")) return "资产";
        if (p.Contains("/scripts/") || p.EndsWith(".cs") || p.EndsWith(".cslist")) return "脚本";
        if (p.Contains("/skin") || p.Contains("/textures/")) return "皮肤";
        if (p.Contains("/subscene")) return "子场景";
        if (p.EndsWith(".vap") || p.Contains("/atom/")) return "预设";
        return "其他";
    }
    public static bool Picture(string name) => Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp";
    public static MemoryStream ReadLimited(ZipArchiveEntry entry)
    {
        const int max = 16 << 20;
        if (entry.Length > max) throw new InvalidDataException("单个条目超出 16 MiB 限制");
        using var input = entry.Open();
        var bytes = new byte[(int)entry.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("条目长度异常");
        return new MemoryStream(bytes, false);
    }
    static void Collect(JsonElement parent, HashSet<string> names)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty("dependencies", out var deps)) return;
        if (deps.ValueKind == JsonValueKind.Object)
            foreach (var child in deps.EnumerateObject())
            {
                names.Add(child.Name.Trim());
                Collect(child.Value, names);
            }
        else if (deps.ValueKind == JsonValueKind.Array)
            foreach (var item in deps.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String) names.Add(item.GetString().Trim());
    }
    public static void Scan(Package p, string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            HashSet<string> types = [];
            ZipArchiveEntry meta = null;
            foreach (var e in zip.Entries)
            {
                if (e.Name.Length == 0) continue;
                p.FileCount++;
                if (e.FullName.Equals("meta.json", StringComparison.OrdinalIgnoreCase)) { meta = e; continue; }
                if (Picture(e.Name)) { p.Pictures++; continue; }
                var type = TypeOf(e.FullName);
                if (type != "其他") types.Add(type);
            }
            p.Types = types.Count == 0 ? ["其他"] : Categories.Where(types.Contains).ToArray();
            if (meta == null) throw new InvalidDataException("缺少 meta.json");
            using var data = ReadLimited(meta);
            using var reader = new StreamReader(data);
            using var json = JsonDocument.Parse(reader.ReadToEnd().TrimEnd('\0'), new JsonDocumentOptions
            { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 256 });
            var root = json.RootElement;
            if (root.TryGetProperty("licenseType", out var license) && license.ToString().Length > 0) p.License = license.ToString();
            if (root.TryGetProperty("description", out var description)) p.Description = description.ToString();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Collect(root, names);
            p.Needs = names.Where(x => x.Length > 0 && !x.Equals(p.Name, StringComparison.OrdinalIgnoreCase)).Order().ToArray();
        }
        catch (Exception e)
        {
            p.Error = e is JsonException ? "meta.json 格式异常 · " + e.Message : e.Message;
            if (e is InvalidDataException && p.FileCount == 0)
            {
                try
                {
                    using var stream = File.OpenRead(path);
                    Span<byte> header = new byte[16];
                    var prefix = System.Text.Encoding.ASCII.GetString(header[..stream.Read(header)]).ToLowerInvariant();
                    p.Error = prefix.StartsWith("<html") || prefix.StartsWith("<!doctype")
                        ? "文件实际是 HTML 网页" : "无法读取 ZIP 目录，可能下载不完整";
                }
                catch (IOException) { }
            }
        }
    }
}

public class Library(string root)
{
    public const string Active = "AddonPackages", Store = "AllPackages";
    public readonly string Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    public Package[] Packages { get; private set; } = [];
    public int Hits { get; private set; }
    public string CacheFile => Path.Combine(Local.Cache, Local.Id(Root) + "-v1.json");
    public readonly DependencyGraph Graph = new();
    static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
    readonly Dictionary<string, Package> byName = new(CI);
    readonly Dictionary<string, Package[]> byBase = new(CI);

    public void Scan(Action<int, int> progress = null, bool refresh = false)
    {
        if (!Directory.Exists(Path.Combine(Root, Active))) throw new IOException("请选择含 AddonPackages 的 VaM 根目录");
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        var files = new List<FileInfo>();
        foreach (var dir in new[] { Active, Store })
        {
            var folder = new DirectoryInfo(Path.Combine(Root, dir));
            if (folder.LinkTarget != null) throw new IOException("不支持符号链接目录 " + dir);
            if (folder.Exists) files.AddRange(folder.EnumerateFiles("*.var", options));
        }
        Dictionary<string, Package> previous = new();
        if (!refresh)
        {
            try { previous = Local.Read<Dictionary<string, Package>>(CacheFile); }
            catch (JsonException) { /* rebuild */ }
        }
        var results = new Package[files.Count];
        int hits = 0, done = 0;
        Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var f = files[i];
            var rel = Path.GetRelativePath(Root, f.FullName);
            if (previous.TryGetValue(rel, out var p) && p.FilePath == rel && p.Stamp == f.LastWriteTimeUtc.Ticks && p.Size == f.Length && p.Error == "")
                Interlocked.Increment(ref hits);
            else
            {
                p = new Package { FilePath = rel, Size = f.Length, Stamp = f.LastWriteTimeUtc.Ticks };
                VarReader.Scan(p, f.FullName);
            }
            results[i] = p;
            var n = Interlocked.Increment(ref done);
            if (n % 100 == 0 || n == files.Count) progress?.Invoke(n, files.Count);
        });
        Hits = hits;
        Packages = results.OrderBy(p => p.Name, CI).ThenBy(p => p.FilePath).ToArray();
        if (hits != files.Count || previous.Count != files.Count || refresh)
            Local.Save(CacheFile, Packages.ToDictionary(p => p.FilePath));
        Index();
    }

    public Package Resolve(string need)
    {
        if (byName.TryGetValue(need, out var exact)) return exact.Error == "" && !exact.Duplicate ? exact : null;
        if (!need.EndsWith(".latest", StringComparison.OrdinalIgnoreCase) && !need.Contains(".min", StringComparison.OrdinalIgnoreCase)) return null;
        DependencyVersionInfo info;
        try { info = DependencyVersionInfo.Parse(need); }
        catch (OverflowException) { return null; }
        if (info.VersionType == DependencyVersionType.Exact || !byBase.TryGetValue(info.BaseName, out var candidates)) return null;
        return candidates.FirstOrDefault(p => p.Error == "" && !p.Duplicate && p.Version >= 0 && info.IsSatisfiedBy(p.Version));
    }

    void Index()
    {
        byName.Clear();
        byBase.Clear();
        foreach (var group in Packages.GroupBy(p => p.Name, CI))
        {
            byName[group.Key] = group.OrderBy(p => p.Error.Length).ThenByDescending(p => p.Loaded).First();
            if (group.Count() > 1) foreach (var p in group) p.Duplicate = true;
        }
        foreach (var group in byName.Values.GroupBy(p => p.Base, CI))
            byBase[group.Key] = group.OrderByDescending(p => p.Version).ToArray();
        var files = Packages.ToDictionary(p => p.FilePath);
        var nodes = new Dictionary<string, VarMetadata>();
        foreach (var p in Packages)
        {
            p.Old = p.Version < byBase[p.Base][0].Version;
            var paths = new HashSet<string>();
            foreach (var need in p.Needs)
            {
                var target = Resolve(need);
                if (target == null) p.Missing.Add(need);
                else if (target != p) paths.Add(target.FilePath);
            }
            nodes[p.FilePath] = new VarMetadata
            {
                CreatorName = p.Author,
                PackageName = p.Base.Length > p.Author.Length ? p.Base[(p.Author.Length + 1)..] : p.Name,
                Version = p.Version,
                FilePath = p.FilePath,
                Dependencies = paths.ToArray(),
                IsCorrupted = p.Error != ""
            };
        }
        Graph.Build(nodes, resolvedPaths: true);
        foreach (var p in Packages)
        {
            foreach (var id in Graph.GetDependencies(p.FilePath))
            {
                var target = files[id];
                p.Dependencies.Add(target);
                target.Reverse.Add(p);
            }
        }
    }
    public static HashSet<Package> Closure(IEnumerable<Package> selection)
    {
        var todo = new Stack<Package>(selection);
        var seen = new HashSet<Package>();
        while (todo.TryPop(out var p))
            if (seen.Add(p)) foreach (var d in p.Dependencies) todo.Push(d);
        return seen;
    }
}
