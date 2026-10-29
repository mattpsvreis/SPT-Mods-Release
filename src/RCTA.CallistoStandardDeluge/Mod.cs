using System.Reflection;
using SemanticVersioning;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Spt.Mod;
using Range = SemanticVersioning.Range;
using WttLib = WTTServerCommonLib.WTTServerCommonLib;
using Version = SemanticVersioning.Version;

namespace RCTA.CallistoStandardDeluge;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.rcta.callisto";
    public string Name { get; init; } = "RCTA - Callisto Standard, Deluge [CODMW3]";
    public string Author { get; init; } = "TRAPPUSSY";
    public List<string>? Contributors { get; init; }
    public Version Version { get; init; } = new("1.0.4");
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
public class CallistoMod(WttLib wtt) : IOnLoad
{
    public async Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var assembly = Assembly.GetExecutingAssembly();
        await wtt.CustomClothingService.CreateCustomClothing(assembly, null);
        await wtt.CustomHeadService.CreateCustomHeads(assembly, null);
    }
}
