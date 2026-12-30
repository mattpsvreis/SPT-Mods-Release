using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils;
using Range = SemanticVersioning.Range;
using Version = SemanticVersioning.Version;

namespace FemReshapeEverythingServer;

public sealed record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.trappuss.femreshapeeverything"; // same GUID as the client plugin
    public string Name { get; init; } = "FemReshapeEverything";
    public string Author { get; init; } = "TRAPPUSS";
    public List<string>? Contributors { get; init; }
    public Version Version { get; init; } = new("3.0.0");
    public Range SptVersion { get; init; } = new("~5.0.0");
    public bool HasPrepatcher { get; init; } = false;
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, Range>? ModDependencies { get; init; }
    public string? Url { get; init; } = "https://github.com/trappuss/SPT-Mods-Release";
    public string License { get; init; } = "MIT";
}

/// <summary>What the client asks: put this item template in this equipment slot.</summary>
public sealed record EquipRequest : IRequestData
{
    public string? Slot { get; set; }
    public string? Template { get; set; }
}

/// <summary>
/// POST /fem/equip {Slot, Template}: the CATALOGUE's "Equip on click" for gear. Removes what the player's equipment
/// slot holds (the item and everything inside it), puts a new item of the template there (its default preset when it
/// has one, so armour comes with its plates), saves the profile and answers with the changes in the game's own form
/// (items new and del), which the client applies to its inventory as it does after a trade.
/// The client asks the player first and lists everything that will be deleted.
/// </summary>
[Injectable(TypePriority = OnLoadOrder.Routers + 1)]
public sealed class EquipRouter(JsonUtil jsonUtil, Equipper equipper) : StaticRouter(jsonUtil, [
    new RouteAction<EquipRequest>("/fem/equip",
        async (url, info, sessionId, output, ct) => await equipper.Equip(sessionId, info))
])
{
}

/// <summary>What the client asks: wear this head.</summary>
public sealed record HeadRequest : IRequestData
{
    public string? Head { get; set; }
}

/// <summary>
/// POST /fem/head {Head}: the CATALOGUE's "Equip on click" for heads. The stock server keeps no head choice (it drops a
/// "head" customization), so this sets the PMC's head to one it has unlocked (the game's customization storage or the
/// profile's own unlocks) for its side, and saves the profile. POST /fem/hello answers so the client knows this part is there.
/// </summary>
[Injectable(TypePriority = OnLoadOrder.Routers + 1)]
public sealed class HeadRouter(JsonUtil jsonUtil, HeadSaver saver) : StaticRouter(jsonUtil, [
    new RouteAction<HeadRequest>("/fem/head",
        async (url, info, sessionId, output, ct) => await saver.Save(sessionId, info)),
    new RouteAction<HeadRequest>("/fem/hello",
        (url, info, sessionId, output, ct) => new ValueTask<string>(jsonUtil.Serialize(new { ok = true, version = "3.0.0", head = true })!))
])
{
}

[Injectable(InjectionType = InjectionType.Singleton)]
public sealed class HeadSaver(
    ISptLogger<HeadSaver> logger,
    ProfileHelper profileHelper,
    TemplateTable templates,
    SaveServer saveServer,
    JsonUtil jsonUtil)
{
    // The parent of every head in templates/customization.
    private const string HeadNode = "5cc085e214c02e000c6bea67";

    public async ValueTask<string> Save(MongoId sessionId, HeadRequest request)
    {
        string Fail(string why)
        {
            logger.Warning("[Fem] head refused: " + why);
            return jsonUtil.Serialize(new { ok = false, error = why })!;
        }

        if (request == null || string.IsNullOrEmpty(request.Head) || !MongoId.IsValidMongoId(request.Head))
        {
            return Fail(request?.Head + " is not a head id");
        }
        var id = new MongoId(request.Head);
        if (!templates.Customization.TryGetValue(id, out var head) || head?.Parent != HeadNode)
        {
            return Fail("no head " + id);
        }
        var pmc = profileHelper.GetPmcProfile(sessionId);
        if (pmc?.Customization == null)
        {
            return Fail("no profile");
        }
        string side = pmc.Info?.Side ?? "";
        if (head.Properties?.Side is { Count: > 0 } sides && !sides.Any(s => string.Equals(s, side, StringComparison.OrdinalIgnoreCase)))
        {
            return Fail("the head is not for " + side);
        }
        var unlocked = (templates.CustomisationStorage ?? new List<CustomisationStorage>())
            .Concat(profileHelper.GetFullProfile(sessionId)?.CustomisationUnlocks ?? new List<CustomisationStorage>())
            .Any(c => c.Id == id && string.Equals(c.Type, "head", StringComparison.OrdinalIgnoreCase));
        if (!unlocked)
        {
            return Fail("the head is not unlocked for this character");
        }
        pmc.Customization.Head = id;
        await saveServer.SaveProfileAsync(sessionId, CancellationToken.None);
        logger.Debug("[Fem] head " + id + " (" + head.Name + ") worn");
        return jsonUtil.Serialize(new { ok = true })!;
    }
}

[Injectable(InjectionType = InjectionType.Singleton)]
public sealed class Equipper(
    ISptLogger<Equipper> logger,
    ProfileHelper profileHelper,
    PresetHelper presetHelper,
    TemplateTable templates,
    SaveServer saveServer,
    JsonUtil jsonUtil)
{
    // The slots the CATALOGUE offers: never weapons, pockets or the secure container.
    private static readonly HashSet<string> Slots = new(StringComparer.Ordinal)
    {
        "Headwear", "Earpiece", "FaceCover", "Eyewear", "ArmorVest", "TacticalVest", "Backpack", "ArmBand"
    };

    public async ValueTask<string> Equip(MongoId sessionId, EquipRequest request)
    {
        string Fail(string why)
        {
            logger.Warning("[Fem] equip refused: " + why);
            return jsonUtil.Serialize(new { ok = false, error = why })!;
        }

        if (request == null)
        {
            return Fail("no request");
        }
        if (string.IsNullOrEmpty(request.Slot) || !Slots.Contains(request.Slot))
        {
            return Fail("slot " + request.Slot + " is not one gear can be equipped to from here");
        }
        if (string.IsNullOrEmpty(request.Template) || !MongoId.IsValidMongoId(request.Template))
        {
            return Fail(request.Template + " is not an item id");
        }
        var tpl = new MongoId(request.Template);
        if (!templates.Items.TryGetValue(tpl, out var template) || template.Type != "Item")
        {
            return Fail("no item " + tpl);
        }
        var pmc = profileHelper.GetPmcProfile(sessionId);
        var items = pmc?.Inventory?.Items;
        var equipment = pmc?.Inventory?.Equipment;
        if (pmc == null || items == null || equipment == null)
        {
            return Fail("no profile");
        }
        string equipmentId = equipment.Value.ToString();

        // What the slot holds now, with everything inside it.
        var old = items.FirstOrDefault(i => i.ParentId == equipmentId && i.SlotId == request.Slot);
        var deleted = new List<Item>();
        if (old != null)
        {
            var ids = new HashSet<string> { old.Id.ToString() };
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var i in items)
                {
                    if (i.ParentId != null && ids.Contains(i.ParentId) && ids.Add(i.Id.ToString()))
                    {
                        grew = true;
                    }
                }
            }
            deleted = items.Where(i => ids.Contains(i.Id.ToString())).ToList();
        }

        // The new item: its default preset (armour with its plates, a helmet with its parts) or the bare item.
        var added = NewTree(tpl);
        var root = added[0];
        root.ParentId = equipmentId;
        root.SlotId = request.Slot;
        root.Location = null;

        var gone = new HashSet<Item>(deleted);
        items.RemoveAll(gone.Contains);
        items.AddRange(added);
        await saveServer.SaveProfileAsync(sessionId, CancellationToken.None);

        logger.Debug("[Fem] equipped " + template.Name + " (" + tpl + ") to " + request.Slot + ": " + added.Count + " item(s) added, " +
                    deleted.Count + " deleted" + (old != null ? " (was " + old.Template + " with " + (deleted.Count - 1) + " inside)" : ""));

        string pmcId = pmc.Id!.Value.ToString();
        var changes = new Dictionary<string, object>
        {
            [pmcId] = new
            {
                items = new
                {
                    @new = added,
                    change = Array.Empty<Item>(),
                    // Only the top item: the client removes what is inside it with it.
                    del = old != null ? new object[] { new { _id = old.Id.ToString() } } : Array.Empty<object>()
                }
            }
        };
        return jsonUtil.Serialize(new { ok = true, deleted = deleted.Count, added = added.Count, profileChanges = changes })!;
    }

    private List<Item> NewTree(MongoId tpl)
    {
        Preset? preset = null;
        try
        {
            preset = presetHelper.GetDefaultPreset(tpl);
        }
        catch
        {
        }
        var source = preset?.Items is { Count: > 0 } && preset.Items.Any(i => i.Template == tpl) ? preset.Items : null;
        if (source == null)
        {
            return new List<Item> { new Item { Id = new MongoId(), Template = tpl } };
        }
        // Fresh ids for every part, parents followed.
        var map = source.ToDictionary(i => i.Id.ToString(), _ => new MongoId());
        var rootOld = source.FirstOrDefault(i => i.Id.ToString() == preset!.Parent.ToString()) ?? source.First(i => i.Template == tpl);
        var tree = new List<Item>();
        foreach (var i in source)
        {
            var copy = new Item
            {
                Id = map[i.Id.ToString()],
                Template = i.Template,
                ParentId = i.ParentId != null && map.TryGetValue(i.ParentId, out var p) ? p.ToString() : i.ParentId,
                SlotId = i.SlotId,
                Location = i.Location,
                // A copy: the preset's own Upd must never change with the player's item.
                Upd = i.Upd != null ? jsonUtil.Deserialize<Upd>(jsonUtil.Serialize(i.Upd)) : null,
            };
            if (ReferenceEquals(i, rootOld))
            {
                tree.Insert(0, copy);
            }
            else
            {
                tree.Add(copy);
            }
        }
        return tree;
    }
}
