// Server part of DLC - COD Head Pack 1: registers the heads in db/CustomHeads with WTT-CommonLib.
// WTT-CommonLib is found at runtime rather than referenced at build time, so the pack works with any
// WTT-CommonLib 4.0.x instead of only the exact version it was built against.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Spt.Mod;
using Range = SemanticVersioning.Range;
using Version = SemanticVersioning.Version;

namespace DLCCODHeadPack1;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.trappuss.dlc-cod-head-pack-1";
    public string Name { get; init; } = "DLC - COD Head Pack 1";
    public string Author { get; init; } = "TRAPPUSS";
    public List<string>? Contributors { get; init; }
    public Version Version { get; init; } = new("3.0.0");
    public Range SptVersion { get; init; } = new("~5.0.0");
    public bool HasPrepatcher { get; init; }
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, Range>? ModDependencies { get; init; } = new()
    {
        { "com.wtt.commonlib", new Range("~4.0.0") }
    };
    public string? Url { get; init; } = "https://github.com/trappuss/SPT-Mods-Release";
    public string License { get; init; } = "MIT";
}

// Runs after WTT-CommonLib's own setup (TypePriority 100000).
[Injectable(InjectionType.Transient, int.MaxValue, TypePriority = 100002)]
public class HeadPackMod(IServiceProvider services) : IOnLoad
{
    private const string WttAssembly = "WTT-ServerCommonLib";
    private const string WttType = "WTTServerCommonLib.WTTServerCommonLib";

    public async Task OnLoadAsync(CancellationToken cancellationToken)
    {
        Assembly assembly = Assembly.GetExecutingAssembly();
        string root = Path.GetDirectoryName(assembly.Location) ?? "";
        if (!Directory.Exists(Path.Combine(root, "db", "CustomHeads")))
            return;

        Type? wttType = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == WttAssembly)
            ?.GetType(WttType);
        object? wtt = wttType == null ? null : services.GetService(wttType);
        object? headService = wtt?.GetType().GetProperty("CustomHeadService")?.GetValue(wtt);
        MethodInfo? create = headService?.GetType().GetMethods()
            .FirstOrDefault(m => m.Name == "CreateCustomHeads"
                && m.GetParameters().Length >= 1
                && m.GetParameters()[0].ParameterType == typeof(Assembly)
                && m.GetParameters().Skip(1).All(p => p.HasDefaultValue));
        if (create == null)
            throw new InvalidOperationException(
                "DLC - COD Head Pack 1 could not find WTT-CommonLib's head service. Install WTT-CommonLib 4.0.x.");

        object?[] args = create.GetParameters()
            .Select((p, i) => i == 0 ? assembly : p.DefaultValue)
            .ToArray();
        if (create.Invoke(headService, args) is Task task)
            await task;
    }
}
