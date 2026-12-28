namespace PoeTw.Core.Market;

public enum MarketKind { Exchange, Unique, Gem }

// poe.ninja 的一個價格分類。同一份清單供下載與解析使用。
public sealed record MarketType(string Name, MarketKind Kind);

public static class MarketTypes
{
    // POE1（2026-12 查證）：兌換類走 exchange 端點，其餘走 stash 端點。
    public static readonly MarketType[] Poe1 =
    [
        .. new[] { "Currency", "Fragment", "Runegraft", "AllflameEmber", "Tattoo", "Omen", "Artifact", "DivinationCard", "Astrolabe", "DeliriumOrb", "Oil", "Scarab", "Fossil", "Resonator", "Essence" }.Select(t => new MarketType(t, MarketKind.Exchange)),
        .. new[] { "UniqueWeapon", "UniqueArmour", "UniqueAccessory", "UniqueFlask", "UniqueJewel", "UniqueRelic", "UniqueTincture", "UniqueMap" }.Select(t => new MarketType(t, MarketKind.Unique)),
        new("SkillGem", MarketKind.Gem),
    ];

    public static string Url(GameId game, string league, MarketType type) =>
        $"/{game.Code()}/api/economy/{(type.Kind == MarketKind.Exchange ? "exchange/current/overview" : "stash/current/item/overview")}?league={Uri.EscapeDataString(league)}&type={type.Name}";
}
