using System.Linq;
using Content.Shared._Mriya.Zombies;
using Robust.Client.GameObjects;

namespace Content.Client._Mriya.Zombies;

public sealed class MriyaSeveredPartTintSystem : VisualizerSystem<MriyaSeveredPartTintComponent>
{
    protected override void OnAppearanceChange(EntityUid uid, MriyaSeveredPartTintComponent component, ref AppearanceChangeEvent args)
    {
        if (args.Sprite == null)
            return;

        if (!AppearanceSystem.TryGetData<Color>(uid, MriyaSeveredPartVisuals.SkinTint, out var color, args.Component))
            return;

        for (var i = 0; i < args.Sprite.AllLayers.Count(); i++)
        {
            SpriteSystem.LayerSetColor((uid, args.Sprite), i, color);
        }
    }
}
