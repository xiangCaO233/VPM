using System.IO.Compression;
using System.Text.Json;

namespace VpmLinux;

internal static class SelfTest
{
    public static int Run(string parent)
    {
        var root = Path.Combine(Path.GetFullPath(parent), "vpm-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        void Check(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException(what);
            Console.WriteLine("PASS " + what);
        }
        void Package(string name, params string[] needs)
        {
            var path = Path.Combine(root, Library.Store, "子目录", name + ".var");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            zip.CreateEntry("Custom/Clothing/Female/Test.vam");
            using var json = zip.CreateEntry("meta.json").Open();
            JsonSerializer.Serialize(json, new { dependencies = needs.ToDictionary(n => n, n => new object()) });
        }
        try
        {
            Directory.CreateDirectory(Path.Combine(root, Library.Active));
            Package("Test.Scene.1", "Test.B.latest", "Test.C.min2", "Test.Missing.1");
            Package("Test.B.1");
            Package("Test.B.10", "Test.C.3");
            Package("Test.C.3", "Test.Scene.1");
            var lib = new Library(root);
            lib.Scan();
            lib.Scan();
            Check(lib.Packages.Length == 4 && lib.Hits == 4 && lib.Packages.All(p => p.Types.SequenceEqual(new[] { "服装" })), "scan and cache");
            var scene = lib.Resolve("Test.Scene.1");
            var deps = Library.Closure([scene]);
            Check(deps.Count == 3 && !deps.Contains(lib.Resolve("Test.B.1")) && lib.Resolve("Test.C.min4") == null && lib.Resolve("Test.B.2") == null, "latest, minimum, exact and cycle");
            Check(scene.Missing.SequenceEqual(new[] { "Test.Missing.1" }) && lib.Resolve("Test.C.3").Reverse.Count == 2, "missing and reverse dependencies");
            var manager = new Moves(lib);
            var plan = manager.Plan(deps, Library.Active);
            manager.Run(plan);
            Check(plan.All(m => File.Exists(m.Target) && !File.Exists(m.Source)), "load, including subfolders");
            manager.Run(manager.Undo());
            Check(plan.All(m => File.Exists(m.Source) && !File.Exists(m.Target)), "undo");
            File.WriteAllText(plan[^1].Target, "protected");
            try { manager.Run(plan); } catch (IOException) { }
            Check(File.ReadAllText(plan[^1].Target) == "protected" && plan.All(m => File.Exists(m.Source)), "collision preflight");
            File.Delete(plan[^1].Target);
            File.WriteAllText(Path.Combine(root, "block"), "no directory");
            var broken = plan.ToList();
            broken[^1] = broken[^1] with { Target = Path.Combine(root, "block", Path.GetFileName(plan[^1].Source)) };
            try { manager.Run(broken); } catch (IOException) { }
            Check(plan.All(m => File.Exists(m.Source) && !File.Exists(m.Target)), "rollback after partial failure");
            File.Copy(plan[0].Source, plan[0].Target);
            File.WriteAllText(Path.Combine(root, Library.Active, "Bad.Web.1.var"), "<html>invalid");
            lib.Scan();
            Check(lib.Packages.Count(p => p.Duplicate) == 2 && lib.Resolve(Path.GetFileNameWithoutExtension(plan[0].Source)) == null && lib.Resolve("Bad.Web.1") == null, "duplicates and unreadable files");
            // The identical target path must still stop the entire unload.
            var collision = manager.Plan(lib.Packages, Library.Store);
            bool blocked = false;
            try { manager.Run(collision); } catch (IOException) { blocked = true; }
            Check(blocked && collision.All(m => File.Exists(m.Source)), "unload refuses existing target");

            // Same filenames in distinct subdirectories and invalid VARs can
            // be archived together without discarding data or allowing a load.
            var other = Path.Combine(root, Library.Active, "other", Path.GetFileName(plan[0].Target));
            Directory.CreateDirectory(Path.GetDirectoryName(other));
            File.Move(plan[0].Source, other);
            File.Move(plan[1].Source, plan[1].Target);
            lib.Scan();
            var full = manager.Plan(lib.Packages, Library.Store);
            Check(full.Count == 4, "unload skips packages already in store");
            manager.Run(full);
            lib.Scan();
            Check(lib.Packages.All(p => !p.Loaded) && full.All(m => File.Exists(m.Target)), "unload all including unreadable and duplicates");
            foreach (var p in lib.Packages.Where(p => p.Duplicate || p.Error != ""))
            {
                blocked = false;
                try { manager.Plan([p], Library.Active); } catch (IOException) { blocked = true; }
                Check(blocked, "reject direct load of flagged package");
            }
            manager.Run(manager.Undo());
            Check(full.All(m => File.Exists(m.Source) && !File.Exists(m.Target)), "restore all original subdirectories");
            return 0;
        }
        finally
        {
            Directory.Delete(root, true);
            File.Delete(new Library(root).CacheFile);
            var journal = Path.Combine(Local.State, Local.Id(root) + "-moves.json");
            File.Delete(journal);
            File.Delete(journal + ".lock");
        }
    }
}
