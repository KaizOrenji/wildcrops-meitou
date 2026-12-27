using Meitou.Game.Ui;
using Meitou.Localisation;

namespace KenshiPorts.WildCrops;

sealed class FrenchCropText : IUiExtension
{
    static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["dot_wildcrop_greenfruit"] = "Plant sauvage de légumes verts",
        ["dot_wildcrop_cactus"] = "Plant sauvage de cactus",
        ["dot_wildcrop_rice"] = "Plant sauvage de riz des marais",
        ["dot_wildcrop_wheat"] = "Plant sauvage de blé",
        ["dot_wildcrop_hemp"] = "Plant sauvage de chanvre",
        ["dot_wildcrop_cotton"] = "Plant sauvage de coton",
    };

    public string Id => "wild-crops-french";

    public void Register(UiRegistration registration) => registration.AddText(text =>
        text is { Kind: ShownTextKind.Record, Field: "name" } ? Names.GetValueOrDefault(text.Key) : null);
}

