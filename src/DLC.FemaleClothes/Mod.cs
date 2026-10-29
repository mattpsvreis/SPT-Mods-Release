using System.Reflection;
using SemanticVersioning;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Spt.Mod;
using Range = SemanticVersioning.Range;
using WttLib = WTTServerCommonLib.WTTServerCommonLib;
using Version = SemanticVersioning.Version;

namespace DLC.FemaleClothes;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "dlc.femaleclothes";
    public string Name { get; init; } = "DLC - Vanilla Fem Clothing";
    public string Author { get; init; } = "WUVGAWORE";
    public List<string>? Contributors { get; init; }
    public Version Version { get; init; } = new("1.0.3");
    public Range SptVersion { get; init; } = new("~4.1.0");
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, Range> ModDependencies { get; init; } = new()
    {
        { "com.wtt.commonlib", new Range("~3.0.3") }
    };
    public string? Url { get; init; } = "https://github.com/trappuss/SPT-Mods-Release";
    public bool HasPrepatcher { get; init; }
    public string License { get; init; } = "CC BY-NC-ND 3.0";
}

[Injectable(InjectionType.Transient, TypePriority = OnLoadOrder.Preload + 2)]
public class FemaleClothes(WttLib wtt) : IOnLoad
{
    public async Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var assembly = Assembly.GetExecutingAssembly();
        if (wtt.CustomClothingService == null)
        {
            Console.WriteLine("[DLC.FemaleClothes] CustomClothingService is not available. Make sure WTT-ServerCommonLib is installed.");
            return;
        }

        await wtt.CustomClothingService.CreateCustomClothing(assembly, null);
    }
}
