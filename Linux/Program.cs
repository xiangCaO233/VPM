using Avalonia;
using System.Diagnostics;
namespace VpmLinux;

public class Program
{
    public static int Main(string[] args)
    {
        if (args is ["--self-test", var parent]) return SelfTest.Run(parent);
        if (args is ["--report", var source, var report])
        {
            var index = new Library(source);
            index.Scan();
            using var output = File.Open(report, FileMode.CreateNew);
            MainWindow.WriteReport(index, output).GetAwaiter().GetResult();
            return 0;
        }
        if (args is ["--scan", var root])
        {
            var sw = Stopwatch.StartNew();
            var lib = new Library(root);
            lib.Scan();
            var all = lib.Packages;
            Console.WriteLine($"总数 {all.Length}  已加载 {all.Count(p => p.Loaded)}  命中 {lib.Hits}  {sw.Elapsed.TotalSeconds:F2}s");
            Console.WriteLine($"异常 {all.Count(p => p.Error.Length > 0)}  缺依赖 {all.Count(p => p.Missing.Count > 0)}  重复 {all.Count(p => p.Duplicate)}  依赖边 {lib.Graph.TotalDependencyLinks}");
            foreach (var group in all.SelectMany(p => p.Types).GroupBy(x => x)) Console.WriteLine($"{group.Key} {group.Count()}");
            foreach (var p in all.Where(p => p.Error != "" || p.Duplicate).Take(20)) Console.WriteLine($"{p.FilePath}  {p.Error}");
            return 0;
        }
        return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}
