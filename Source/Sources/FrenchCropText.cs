using Meitou.Game.Ui;
using Meitou.Localisation;

namespace KenshiPorts.WildCrops;

sealed class FrenchCropText : IUiExtension
{
    static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["110-WildCrops.mod"] = "Plant sauvage de légumes verts",
        ["111-WildCrops.mod"] = "Plant sauvage de cactus",
        ["112-WildCrops.mod"] = "Plant sauvage de riz des marais",
        ["113-WildCrops.mod"] = "Plant sauvage de blé",
        ["114-WildCrops.mod"] = "Plant sauvage de chanvre",
        ["115-WildCrops.mod"] = "Plant sauvage de coton",
    };

    public string Id => "wild-crops-french";

    public void Register(UiRegistration registration) => registration.AddText(text =>
        text is { Kind: ShownTextKind.Record, Field: "name" } ? Names.GetValueOrDefault(text.Key) : null);
}

