namespace PoeTw.Core.Ground;

public static class GroundRules
{
    // 價值取決於詞綴、稀有度或鑑定結果的種類：地面標籤上看不出來，一律不估價。
    private static readonly HashSet<string> Gear = new(StringComparer.Ordinal)
    {
        "Body Armour", "Helmet", "Gloves", "Boots", "Shield", "TowerShield", "Targe", "Buckler", "CrestShield", "Focus", "Quiver", "Belt", "Ring", "Amulet", "Talisman",
        "One Hand Sword", "Two Hand Sword", "Thrusting One Hand Sword", "One Hand Axe", "Two Hand Axe", "One Hand Mace", "Two Hand Mace", "Sceptre", "Claw", "Dagger",
        "Rune Dagger", "Wand", "Staff", "Warstaff", "Bow", "Crossbow", "Spear", "Flail", "TrapTool", "FishingRod",
        "Jewel", "AbyssJewel", "LifeFlask", "ManaFlask", "HybridFlask", "UtilityFlask", "Tincture", "AnimalCharm", "Relic", "SanctumSpecialRelic",
        "HeistEquipmentTool", "HeistEquipmentWeapon", "HeistEquipmentUtility", "HeistEquipmentReward", "Trinket", "TowerAugmentation",
        "HeistContract", "HeistBlueprint", "SentinelDrone", "MemoryLine", "ItemisedSanctum", "IncursionArm", "IncursionLeg",
    };

    public static bool Equipment(string itemClass) => Gear.Contains(itemClass);

    public static bool Gem(string itemClass) => itemClass is "Active Skill Gem" or "Support Skill Gem" or "Meta Skill Gem";

    public static bool Map(string itemClass) => itemClass is "Map" or "MapKey";
}
