using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace DTranslate.Util;

/// <summary>
/// Loads, at startup and in the background, every assembly the app can reach, with its resources
/// in the interface language.
/// </summary>
/// <remarks>
/// The app is one 144 MB exe, and .NET opens it again each time it loads an assembly from it for
/// the first time. After a Microsoft Defender engine update (usually some ten minutes after
/// Windows starts) Defender scans the whole file on such an open, for seconds, and whatever
/// thread opened it waits. When that was the UI thread in the middle of a translation, the
/// loading bar froze and the translation took 4–14 s. Loaded up front, nothing is opened later.
/// </remarks>
internal static class AssemblyPreloader
{
    public static void Run()
    {
        var watch = Stopwatch.StartNew();
        var before = AppDomain.CurrentDomain.GetAssemblies().Length;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<Assembly>(AppDomain.CurrentDomain.GetAssemblies());
        foreach (var assembly in queue) seen.Add(assembly.GetName().Name ?? "");
        var failed = 0;

        while (queue.Count > 0)
        {
            var assembly = queue.Dequeue();
            AssemblyName[] references;
            try
            {
                references = assembly.GetReferencedAssemblies();
            }
            catch (Exception)
            {
                continue;
            }
            foreach (var reference in references)
            {
                if (!seen.Add(reference.Name ?? "")) continue;
                try
                {
                    queue.Enqueue(Assembly.Load(reference));
                }
                catch (Exception)
                {
                    // Referenced but not shipped (trimmed away, or only for other platforms).
                    failed++;
                }
            }
        }

        var satellites = LoadSatellites();
        var after = AppDomain.CurrentDomain.GetAssemblies().Length;
        Log.Info($"Warm-up: assemblies preloaded in {watch.ElapsedMilliseconds} ms: {before} -> {after} loaded, " +
                 $"{satellites} with {CultureInfo.CurrentUICulture.Name} resources, {failed} references not shipped");
    }

    /// <summary>
    /// The interface language's resources (exception messages and the like) live in satellite
    /// assemblies, also loaded on first use. Only the ones that exist are loaded.
    /// </summary>
    private static int LoadSatellites()
    {
        var count = 0;
        var culture = CultureInfo.CurrentUICulture;
        if (culture.Name.Length == 0) return 0;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic) continue;
            try
            {
                assembly.GetSatelliteAssembly(culture);
                count++;
            }
            catch (Exception)
            {
                try
                {
                    // ru-RU has none of its own: the resources are under the neutral ru.
                    if (!culture.IsNeutralCulture && culture.Parent.Name.Length > 0)
                    {
                        assembly.GetSatelliteAssembly(culture.Parent);
                        count++;
                    }
                }
                catch (Exception)
                {
                    // No resources in this language for this assembly.
                }
            }
        }
        return count;
    }
}
