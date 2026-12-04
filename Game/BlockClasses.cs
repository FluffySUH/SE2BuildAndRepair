using System.Runtime.CompilerServices;
using Keen.Game2.Simulation.StreamedUI.Categories;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.Library.Definitions;
using Keen.VRage.Library.Utils;

namespace SE2BuildAndRepair.Game;

/// <summary>Sorts blocks into the lines of the priority list, using the categories of the game's build menu.</summary>
internal static class BlockClasses
{
    // Same order as WelderSettings.ClassNames. "Other" has no category.
    private static readonly string?[] Categories =
    [
        "6ac1deec-f4ba-44e3-ad6b-fb0edfcb5666", // Energy
        "0ba7f1f9-8565-41b8-b8c4-205c3174c3ad", // Production
        "b5e83cfe-8f35-452f-91f9-841eafbbc6d6", // Logistics
        "d32591d2-b476-48cb-95a2-2d2ce088f1bc", // Movement
        "c0dd8c33-60bf-451c-9917-9ada62cac06b", // Control
        "aaae53c0-fd61-4c1b-bc68-b50b37df36f7", // Mechanical
        "b544c2c1-2a3b-41fb-85eb-ac95b38df8a2", // Tools
        "e125712d-f0a9-4de9-839f-41c0075a1c2c", // Weapons
        "bd88280e-4e8b-4254-ade2-742b77be6ae0", // Communication
        "300a06f0-7d80-469c-bd3e-b19152cb6b7b", // Automation
        "c385e7c8-3f01-41a0-b766-8c6f2f84548c", // Respawn
        "515c3637-5c34-45cc-a7d4-096aa259b4cd", // Entrances
        "de9f2af3-a4e6-4605-85a6-571423ac769d", // Illumination
        null,                                   // Other
        "83fe8489-80f5-472c-8011-cba2c46c7dd9", // Structural
        "5f499f39-b8e5-48c8-a927-65ea758660c8", // Armor
        "b0a14e3c-9ed2-4410-9a80-063978284a50", // Decor
    ];

    private static readonly ConditionalWeakTable<CubeBlockDefinition, int[]> Known = new();

    public static int[] Of(CubeBlockDefinition block) => Known.GetValue(block, static b =>
    {
        var found = new List<int>();
        if (b.BlockKind != null)
            foreach (var category in Singleton<DefinitionManager>.Instance.GetDefinitionsOfType<CategoryDefinition>())
            {
                int index = Array.IndexOf(Categories, category.Guid.ToString());
                if (index >= 0 && b.BlockKind.BelongsToCategory(category))
                    found.Add(index);
            }
        return found.Count > 0 ? found.ToArray() : [WelderSettings.OtherClass];
    });
}
